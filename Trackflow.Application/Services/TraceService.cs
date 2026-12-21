using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Application.GS1;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Application.Services;

/// <summary>
/// Finds where a code is: an SSCC, a serial number or the element string of a unit, across all work orders. Every lookup
/// starts on an indexed column (the unique SSCC index, the serial index) and reads the chain above the hit with a few
/// small queries; no table is loaded. Soft-deleted rows and rows of deleted work orders are never returned.
/// </summary>
public sealed partial class TraceService
{
    /// <summary>Longest code accepted (an element string of a unit with a lot and a date is about 60 characters).</summary>
    public const int MaxCodeLength = 200;

    /// <summary>Longest serial number that can be stored.</summary>
    public const int MaxSerialLength = 50;

    /// <summary>Most matches one answer lists; <see cref="TraceResultDto.Truncated"/> says when there were more.</summary>
    public const int MaxMatches = 20;

    private const char GS = GS1Service.GroupSeparator;

    [GeneratedRegex(@"^01\d{14}21.")]
    private static partial Regex RawUnitPattern();

    private readonly AppDbContext _context;
    private readonly GS1Parser _parser;

    public TraceService(AppDbContext context, GS1Parser parser)
    {
        _context = context;
        _parser = parser;
    }

    /// <summary>What a code was taken for. <see cref="Sscc"/> is set for an SSCC, <see cref="Serial"/> for a serial number or an element string.</summary>
    public sealed record Interpretation(TraceCodeKind Kind, string Query, string? Sscc, string? Serial, string[]? Gtins)
    {
        /// <summary>A bare 18-digit string with a correct check digit is an SSCC first and a serial number second.</summary>
        public bool AlsoSerial { get; init; }
    }

    /// <summary>
    /// Recognises the code without touching the database. A string that is not a code at all is an
    /// <see cref="InvalidRequestException"/> whose message says what to enter.
    /// </summary>
    public Interpretation Interpret(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new InvalidRequestException("Enter a code to trace: an SSCC, a serial number or a GS1 element string.");

        var text = code.Trim();
        if (text.Length > MaxCodeLength)
            throw new InvalidRequestException($"The code is too long: at most {MaxCodeLength} characters are accepted.");
        if (text.Any(c => char.IsControl(c) && c != GS))
            throw new InvalidRequestException("The code contains control characters. Enter it as printed or as scanned.");

        // An element string: bracketed, with a symbology identifier, starting with a separator, or the raw (01)(21) form
        if (text[0] is '(' or ']' or GS)
            return FromElementString(text);
        if (RawUnitPattern().IsMatch(text) && TryElementString(text, out var raw))
            return raw;

        if (text.All(char.IsAsciiDigit))
        {
            if (text.Length == 20 && text.StartsWith("00", StringComparison.Ordinal))
            {
                var sscc = text[2..];
                if (!GS1CheckDigit.IsValid(sscc))
                    throw new InvalidRequestException($"Not a valid SSCC: the check digit of {sscc} is wrong (expected {GS1CheckDigit.Calculate(sscc[..^1])}).");
                return new Interpretation(TraceCodeKind.Sscc, sscc, sscc, null, null);
            }

            // 18 digits can be an SSCC; a serial number can look the same, so a valid SSCC is searched first and the serial second
            if (text.Length == 18)
            {
                return GS1CheckDigit.IsValid(text)
                    ? new Interpretation(TraceCodeKind.Sscc, text, text, text, null) { AlsoSerial = true }
                    : new Interpretation(TraceCodeKind.SerialNumber, text, null, text, null);
            }
        }

        if (text.Length > MaxSerialLength)
            throw new InvalidRequestException($"A serial number has at most {MaxSerialLength} characters; an SSCC has 18 digits.");
        if (text.Any(c => !GS1Service.IsCharacterSet82(c)))
            throw new InvalidRequestException("A serial number uses the GS1 character set: digits, letters and !\"%&'()*+,-./:;<=>?_ (no spaces).");

        return new Interpretation(TraceCodeKind.SerialNumber, text, null, text, null);
    }

    public async Task<TraceResultDto> TraceAsync(string? code, CancellationToken cancellationToken = default)
    {
        var interpretation = Interpret(code);

        var kind = interpretation.Kind;
        List<Row> rows;
        if (interpretation.Sscc is { } sscc)
        {
            rows = await FindBySsccAsync(sscc, cancellationToken);
            if (rows.Count == 0 && interpretation.AlsoSerial)
            {
                rows = await FindBySerialAsync(interpretation.Serial!, null, cancellationToken);
                if (rows.Count > 0)
                    kind = TraceCodeKind.SerialNumber;
            }
        }
        else
        {
            rows = await FindBySerialAsync(interpretation.Serial!, interpretation.Gtins, cancellationToken);
        }

        var truncated = rows.Count > MaxMatches;
        if (truncated)
            rows.RemoveRange(MaxMatches, rows.Count - MaxMatches);

        return new TraceResultDto
        {
            Query = interpretation.Query,
            Kind = kind,
            Matches = await ComposeAsync(rows, cancellationToken),
            Truncated = truncated
        };
    }

    private Interpretation FromElementString(string text)
    {
        GS1ParseResult parsed;
        try
        {
            parsed = _parser.Parse(text);
        }
        catch (ArgumentException e)
        {
            throw new InvalidRequestException($"Not a readable GS1 element string: {e.Message}", e);
        }

        if (parsed.Elements.FirstOrDefault(e => !e.Valid) is { } bad)
            throw new InvalidRequestException($"The element ({bad.Ai}) {bad.Title} is not valid: {bad.Error}.");

        var query = string.Concat(parsed.Elements.Select(e => $"({e.Ai}){e.Value}"));
        var gtin = parsed.Elements.FirstOrDefault(e => e.Ai == "01");
        var serial = parsed.Elements.FirstOrDefault(e => e.Ai == "21");
        if (gtin is not null && serial is not null)
            return new Interpretation(TraceCodeKind.ElementString, query, null, serial.Value, GtinForms(gtin.Value));

        if (parsed.Elements.FirstOrDefault(e => e.Ai == "00") is { } sscc)
            return new Interpretation(TraceCodeKind.Sscc, sscc.Value, sscc.Value, null, null);

        throw new InvalidRequestException(
            "To identify a unit an element string needs both (01) GTIN and (21) serial number; to identify a box or pallet it needs (00) SSCC.");
    }

    private bool TryElementString(string text, out Interpretation interpretation)
    {
        try
        {
            interpretation = FromElementString(text);
            return true;
        }
        catch (InvalidRequestException)
        {
            // Digits that only look like (01)(21): it may still be a serial number
            interpretation = null!;
            return false;
        }
    }

    /// <summary>
    /// The forms a 14-digit GTIN is stored in: products keep the GTIN as entered (GTIN-14, 13, 12 or 8 digits), the element
    /// string always pads it to 14.
    /// </summary>
    private static string[] GtinForms(string gtin14) =>
        new[] { 14, 13, 12, 8 }
            .Where(length => gtin14[..(14 - length)].All(c => c == '0'))
            .Select(length => gtin14[(14 - length)..])
            .ToArray();

    // One flat row per hit: the work order, product and customer joined in, the serial or the packing unit that matched
    private sealed class Row
    {
        public Guid WorkOrderId { get; init; }
        public string LotNumber { get; init; } = "";
        public DateTime ExpiryDate { get; init; }
        public WorkOrderStatus WorkOrderStatus { get; init; }
        public Guid ProductId { get; init; }
        public string ProductName { get; init; } = "";
        public string GTIN { get; init; } = "";
        public Guid CustomerId { get; init; }
        public string CustomerName { get; init; } = "";
        public string GLN { get; init; } = "";
        public Guid? SerialId { get; init; }
        public string? Serial { get; init; }
        public SerialNumberStatus? SerialStatus { get; init; }
        public string? GS1Barcode { get; init; }
        public Guid? BoxId { get; init; }
        public Guid? UnitId { get; init; }
    }

    private async Task<List<Row>> FindBySsccAsync(string sscc, CancellationToken cancellationToken)
    {
        // The joins carry the soft-delete filters of work order, product and customer: a unit of a deleted work order has no row
        return await (
            from p in _context.PackingUnits
            where p.SSCC == sscc
            join w in _context.WorkOrders on p.WorkOrderId equals w.Id
            join pr in _context.Products on w.ProductId equals pr.Id
            join c in _context.Customers on pr.CustomerId equals c.Id
            orderby w.CreatedAt descending, w.Id
            select new Row
            {
                WorkOrderId = w.Id, LotNumber = w.LotNumber, ExpiryDate = w.ExpiryDate, WorkOrderStatus = w.Status,
                ProductId = pr.Id, ProductName = pr.Name, GTIN = pr.GTIN,
                CustomerId = c.Id, CustomerName = c.CompanyName, GLN = c.GLN,
                UnitId = p.Id
            })
            .Take(MaxMatches + 1)
            .ToListAsync(cancellationToken);
    }

    private async Task<List<Row>> FindBySerialAsync(string serial, string[]? gtins, CancellationToken cancellationToken)
    {
        var serials = _context.SerialNumbers.Where(s => s.Serial == serial);
        var products = gtins is null ? _context.Products : _context.Products.Where(p => gtins.Contains(p.GTIN));

        return await (
            from s in serials
            join w in _context.WorkOrders on s.WorkOrderId equals w.Id
            join pr in products on w.ProductId equals pr.Id
            join c in _context.Customers on pr.CustomerId equals c.Id
            orderby w.CreatedAt descending, w.Id
            select new Row
            {
                WorkOrderId = w.Id, LotNumber = w.LotNumber, ExpiryDate = w.ExpiryDate, WorkOrderStatus = w.Status,
                ProductId = pr.Id, ProductName = pr.Name, GTIN = pr.GTIN,
                CustomerId = c.Id, CustomerName = c.CompanyName, GLN = c.GLN,
                SerialId = s.Id, Serial = s.Serial, SerialStatus = s.Status, GS1Barcode = s.GS1Barcode,
                BoxId = s.PackingUnitId
            })
            .Take(MaxMatches + 1)
            .ToListAsync(cancellationToken);
    }

    private sealed record UnitRow(Guid Id, PackingUnitType Type, string SSCC, Guid? ParentId);

    /// <summary>Adds the box and pallet above each hit and the item counts of the units shown, in four small queries for the whole page of hits.</summary>
    private async Task<List<TraceMatchDto>> ComposeAsync(List<Row> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return new();

        // Level 1: the units the hits are or sit in (a serial's box, or the matched box or pallet itself)
        var firstIds = rows.Select(r => r.UnitId ?? r.BoxId).Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var units = await LoadUnitsAsync(firstIds, cancellationToken);

        // Level 2: the pallets above those boxes
        var palletIds = units.Values.Where(u => u.Type == PackingUnitType.Box && u.ParentId is not null)
            .Select(u => u.ParentId!.Value).Where(id => !units.ContainsKey(id)).Distinct().ToList();
        foreach (var (id, unit) in await LoadUnitsAsync(palletIds, cancellationToken))
            units[id] = unit;

        var boxIds = units.Values.Where(u => u.Type == PackingUnitType.Box).Select(u => u.Id).ToList();
        var boxCounts = boxIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await _context.SerialNumbers
                .Where(s => s.PackingUnitId != null && boxIds.Contains(s.PackingUnitId.Value))
                .GroupBy(s => s.PackingUnitId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        var palletIdsAll = units.Values.Where(u => u.Type == PackingUnitType.Pallet).Select(u => u.Id).ToList();
        var palletCounts = palletIdsAll.Count == 0
            ? new Dictionary<Guid, int>()
            : await _context.PackingUnits
                .Where(p => p.ParentId != null && palletIdsAll.Contains(p.ParentId.Value))
                .GroupBy(p => p.ParentId!.Value)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        TraceUnitDto? Unit(Guid? id)
        {
            if (id is not { } key || !units.TryGetValue(key, out var unit))
                return null;
            var counts = unit.Type == PackingUnitType.Box ? boxCounts : palletCounts;
            return new TraceUnitDto { Id = unit.Id, SSCC = unit.SSCC, ItemCount = counts.GetValueOrDefault(unit.Id) };
        }

        return rows.Select(row =>
        {
            var matched = row.UnitId is { } id && units.TryGetValue(id, out var m) ? m : null;
            var box = row.SerialId is not null ? Unit(row.BoxId) : matched?.Type == PackingUnitType.Box ? Unit(matched.Id) : null;
            var palletId = matched?.Type == PackingUnitType.Pallet
                ? matched.Id
                : box is not null ? units[box.Id].ParentId : null;
            return new TraceMatchDto
            {
                Level = row.SerialId is not null ? TraceMatchLevel.Serial : matched?.Type == PackingUnitType.Pallet ? TraceMatchLevel.Pallet : TraceMatchLevel.Box,
                WorkOrder = new TraceWorkOrderDto
                {
                    Id = row.WorkOrderId, LotNumber = row.LotNumber, ExpiryDate = WireTime.ToDate(row.ExpiryDate), Status = row.WorkOrderStatus
                },
                Product = new TraceProductDto { Id = row.ProductId, Name = row.ProductName, GTIN = row.GTIN },
                Customer = new TraceCustomerDto { Id = row.CustomerId, Name = row.CustomerName, GLN = row.GLN },
                Pallet = Unit(palletId),
                Box = box,
                Serial = row.SerialId is { } serialId
                    ? new TraceSerialDto { Id = serialId, Serial = row.Serial!, Status = row.SerialStatus!.Value, GS1Barcode = row.GS1Barcode! }
                    : null
            };
        }).ToList();
    }

    private async Task<Dictionary<Guid, UnitRow>> LoadUnitsAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return new();
        return await _context.PackingUnits
            .Where(p => ids.Contains(p.Id))
            .Select(p => new UnitRow(p.Id, p.Type, p.SSCC, p.ParentId))
            .ToDictionaryAsync(p => p.Id, cancellationToken);
    }
}
