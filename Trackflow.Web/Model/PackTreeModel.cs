using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Web.Model;

public enum PackNodeKind { Group, Pallet, Box, Serial }

/// <summary>One row of the packing hierarchy: a named group, a pallet, a box or a serial number.</summary>
public sealed class PackNode
{
    public const string LooseBoxesKey = "g:loose-boxes";
    public const string UnpackedKey = "g:unpacked";

    public required string Key { get; init; }
    public required PackNodeKind Kind { get; init; }
    /// <summary>Id of the pallet, box or serial; null for a group.</summary>
    public Guid? Id { get; init; }
    public required string Title { get; init; }
    public PackNode? Parent { get; set; }
    public List<PackNode> Children { get; } = new();
    public PackingUnitDto? Unit { get; init; }
    public SerialNumberDto? Serial { get; init; }

    public bool Selectable => Kind != PackNodeKind.Group;
    public bool IsExpandable => Kind != PackNodeKind.Serial && Children.Count > 0;
    public int Level { get { var level = 1; for (var p = Parent; p != null; p = p.Parent) level++; return level; } }

    public static string KeyFor(PackNodeKind kind, Guid id) => kind switch
    {
        PackNodeKind.Pallet => "p:" + id,
        PackNodeKind.Box => "b:" + id,
        _ => "s:" + id
    };
}

/// <summary>
/// The packing hierarchy of a work order, built from the flat answer of <c>/api/workorders/{id}/detail</c>:
/// pallets contain boxes, boxes contain serials; boxes without a pallet and serials without a box get their own group.
/// </summary>
public sealed class PackTreeModel
{
    private readonly Dictionary<Guid, PackNode> _byId = new();
    private readonly Dictionary<string, PackNode> _byKey = new();

    public IReadOnlyList<PackNode> Roots { get; }
    public int PalletCount { get; }
    public int BoxCount { get; }
    public int SerialCount => _byId.Values.Count(n => n.Kind == PackNodeKind.Serial);

    private PackTreeModel(List<PackNode> roots, int pallets, int boxes)
    {
        Roots = roots;
        PalletCount = pallets;
        BoxCount = boxes;
        void Index(PackNode node)
        {
            _byKey[node.Key] = node;
            if (node.Id is { } id)
                _byId[id] = node;
            foreach (var child in node.Children)
                Index(child);
        }
        foreach (var root in roots)
            Index(root);
    }

    public PackNode? FindById(Guid id) => _byId.GetValueOrDefault(id);
    public PackNode? FindByKey(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>Selection when the link names none: the first pallet, else the first box, else nothing.</summary>
    public PackNode? DefaultSelection() =>
        Roots.SelectMany(Flatten).FirstOrDefault(n => n.Kind == PackNodeKind.Pallet)
        ?? Roots.SelectMany(Flatten).FirstOrDefault(n => n.Kind == PackNodeKind.Box);

    private static IEnumerable<PackNode> Flatten(PackNode node) =>
        new[] { node }.Concat(node.Children.SelectMany(Flatten));

    public static PackTreeModel Build(WorkOrderDetailDto detail)
    {
        // The detail lists the root packing units with their children nested; flatten defensively and index by id
        var units = new List<PackingUnitDto>();
        var seen = new HashSet<Guid>();
        void Collect(PackingUnitDto unit)
        {
            if (!seen.Add(unit.Id))
                return;
            units.Add(unit);
            foreach (var child in unit.Children)
                Collect(child);
        }
        foreach (var unit in detail.PackingUnits)
            Collect(unit);

        var serialsByUnit = detail.SerialNumbers
            .Where(s => s.PackingUnitId is not null)
            .ToLookup(s => s.PackingUnitId!.Value);

        PackNode SerialNode(SerialNumberDto s) => new()
        {
            Key = PackNode.KeyFor(PackNodeKind.Serial, s.Id), Kind = PackNodeKind.Serial, Id = s.Id, Title = s.Serial, Serial = s
        };

        // Numbering ("Pallet 1", "Box 3") follows the order of the detail, which is stable for a given work order
        var pallets = 0;
        var boxes = 0;
        var numbered = new List<PackNode>();
        foreach (var unit in units)
        {
            var isPallet = unit.Type == PackingUnitType.Pallet;
            var kind = isPallet ? PackNodeKind.Pallet : PackNodeKind.Box;
            numbered.Add(new PackNode
            {
                Key = PackNode.KeyFor(kind, unit.Id), Kind = kind, Id = unit.Id, Unit = unit,
                Title = isPallet ? $"Pallet {++pallets}" : $"Box {++boxes}"
            });
        }
        var nodes = numbered.ToDictionary(n => n.Id!.Value);

        var roots = new List<PackNode>();
        var looseBoxes = new List<PackNode>();
        foreach (var node in numbered)
        {
            var unit = node.Unit!;
            if (unit.ParentId is { } parentId && nodes.TryGetValue(parentId, out var parent))
            {
                node.Parent = parent;
                parent.Children.Add(node);
            }
            else if (node.Kind == PackNodeKind.Pallet)
                roots.Add(node);
            else
                looseBoxes.Add(node);
        }

        foreach (var box in numbered.Where(n => n.Kind == PackNodeKind.Box))
            foreach (var serial in serialsByUnit[box.Id!.Value])
            {
                var child = SerialNode(serial);
                child.Parent = box;
                box.Children.Add(child);
            }

        if (looseBoxes.Count > 0)
        {
            var group = new PackNode { Key = PackNode.LooseBoxesKey, Kind = PackNodeKind.Group, Title = "Not on a pallet" };
            foreach (var box in looseBoxes) { box.Parent = group; group.Children.Add(box); }
            roots.Add(group);
        }

        var unpacked = detail.SerialNumbers
            .Where(s => s.PackingUnitId is null || !nodes.ContainsKey(s.PackingUnitId.Value))
            .ToList();
        if (unpacked.Count > 0)
        {
            var group = new PackNode { Key = PackNode.UnpackedKey, Kind = PackNodeKind.Group, Title = "Not packed" };
            foreach (var serial in unpacked)
            {
                var child = SerialNode(serial);
                child.Parent = group;
                group.Children.Add(child);
            }
            roots.Add(group);
        }

        return new PackTreeModel(roots, pallets, boxes);
    }
}
