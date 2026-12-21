using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using Trackflow.Web.Model;

namespace Trackflow.Tests;

/// <summary>The grouping and counting logic behind the panel's hierarchy and step strip (plain C#, no browser).</summary>
public static class PanelFixtures
{
    public static SerialNumberDto Serial(int n, SerialNumberStatus status, Guid? unit = null) => new()
    {
        Id = Guid.NewGuid(), Serial = n.ToString("D10"), Status = status, PackingUnitId = unit,
        GS1Barcode = $"(01)00614141123452(21){n:D10}(17)281231(10)LOT-1"
    };

    public static PackingUnitDto Unit(PackingUnitType type, int items, Guid? parent = null, params PackingUnitDto[] children) => new()
    {
        Id = Guid.NewGuid(), Type = type, SSCC = "006141410000000" + Random.Shared.Next(100, 999), ParentId = parent, ItemCount = items,
        Children = children.ToList()
    };

    public static WorkOrderDetailDto Detail(IEnumerable<SerialNumberDto> serials, IEnumerable<PackingUnitDto> roots) => new()
    {
        Id = Guid.NewGuid(), Quantity = 25, LotNumber = "LOT-1", ExpiryDate = new DateOnly(2028, 12, 31), Status = WorkOrderStatus.Completed,
        BoxCapacity = 10, PalletCapacity = 2,
        Product = new ProductDto { Name = "Example Tablets", GTIN = "00614141123452" },
        Customer = new CustomerDto { CompanyName = "Example Pharma Ltd.", GLN = "0614141000005" },
        SerialNumbers = serials.ToList(), PackingUnits = roots.ToList()
    };

    /// <summary>2 pallets (2 boxes + 1 box), a box without a pallet, 3 serials per box and 2 serials in no box.</summary>
    public static (WorkOrderDetailDto Detail, PackingUnitDto Pallet1, PackingUnitDto Box1, PackingUnitDto LooseBox) Sample()
    {
        var pallet1 = Unit(PackingUnitType.Pallet, 2);
        var box1 = Unit(PackingUnitType.Box, 3, pallet1.Id);
        var box2 = Unit(PackingUnitType.Box, 3, pallet1.Id);
        var pallet2 = Unit(PackingUnitType.Pallet, 1);
        var box3 = Unit(PackingUnitType.Box, 3, pallet2.Id);
        var loose = Unit(PackingUnitType.Box, 3);
        pallet1.Children.AddRange([box1, box2]);
        pallet2.Children.Add(box3);

        var serials = new List<SerialNumberDto>();
        var n = 1;
        foreach (var box in new[] { box1, box2, box3, loose })
            for (var i = 0; i < 3; i++)
                serials.Add(Serial(n++, SerialNumberStatus.Aggregated, box.Id));
        serials.Add(Serial(n++, SerialNumberStatus.Verified));
        serials.Add(Serial(n++, SerialNumberStatus.Rejected));
        return (Detail(serials, [pallet1, pallet2, loose]), pallet1, box1, loose);
    }
}

public class PackTreeModelTests
{
    [Fact]
    public void Groups_pallets_boxes_and_serials_and_names_the_two_leftover_groups()
    {
        var (detail, _, _, _) = PanelFixtures.Sample();

        var model = PackTreeModel.Build(detail);

        Assert.Equal(["Pallet 1", "Pallet 2", "Not on a pallet", "Not packed"], model.Roots.Select(r => r.Title));
        Assert.Equal(["Box 1", "Box 2"], model.Roots[0].Children.Select(b => b.Title));
        Assert.Equal(3, model.Roots[0].Children[0].Children.Count);
        Assert.Equal(PackNodeKind.Serial, model.Roots[0].Children[0].Children[0].Kind);
        Assert.Equal(["Box 4"], model.Roots[2].Children.Select(b => b.Title));
        Assert.Equal(2, model.Roots[3].Children.Count);
        Assert.Equal(2, model.PalletCount);
        Assert.Equal(4, model.BoxCount);
        Assert.Equal(detail.SerialNumbers.Count, model.SerialCount);
    }

    [Fact]
    public void A_work_order_without_boxes_has_only_the_not_packed_group()
    {
        var detail = PanelFixtures.Detail(Enumerable.Range(1, 4).Select(i => PanelFixtures.Serial(i, SerialNumberStatus.Generated)), []);

        var model = PackTreeModel.Build(detail);

        var group = Assert.Single(model.Roots);
        Assert.Equal("Not packed", group.Title);
        Assert.Null(model.DefaultSelection());
    }

    [Fact]
    public void A_work_order_without_serials_gives_an_empty_tree()
    {
        var model = PackTreeModel.Build(PanelFixtures.Detail([], []));

        Assert.Empty(model.Roots);
    }

    [Fact]
    public void Default_selection_is_the_first_pallet_else_the_first_box()
    {
        var (detail, pallet1, _, _) = PanelFixtures.Sample();
        Assert.Equal(pallet1.Id, PackTreeModel.Build(detail).DefaultSelection()?.Id);

        var box = PanelFixtures.Unit(PackingUnitType.Box, 1);
        var onlyBoxes = PanelFixtures.Detail([PanelFixtures.Serial(1, SerialNumberStatus.Aggregated, box.Id)], [box]);
        Assert.Equal(box.Id, PackTreeModel.Build(onlyBoxes).DefaultSelection()?.Id);
    }

    [Fact]
    public void Nodes_are_found_by_id_and_group_rows_cannot_be_selected()
    {
        var (detail, _, box1, _) = PanelFixtures.Sample();
        var model = PackTreeModel.Build(detail);

        Assert.Equal("Box 1", model.FindById(box1.Id)?.Title);
        Assert.Null(model.FindById(Guid.NewGuid()));
        Assert.False(model.FindByKey(PackNode.UnpackedKey)!.Selectable);
    }
}

public class StatusCountsTests
{
    [Fact]
    public void Counts_each_status_from_the_serials_and_adds_up()
    {
        var serials = new[]
        {
            SerialNumberStatus.Generated, SerialNumberStatus.Generated, SerialNumberStatus.Printed, SerialNumberStatus.Verified,
            SerialNumberStatus.Aggregated, SerialNumberStatus.Aggregated, SerialNumberStatus.Aggregated, SerialNumberStatus.Rejected
        }.Select((s, i) => PanelFixtures.Serial(i, s));

        var counts = StatusCounts.From(serials);

        Assert.Equal(new StatusCounts(2, 1, 1, 3, 1), counts);
        Assert.Equal(8, counts.Total);
        Assert.Equal(3, counts.For(SerialNumberStatus.Aggregated));
    }

    [Fact]
    public void A_step_counts_the_serials_that_reached_it_not_those_still_in_it()
    {
        // 2 generated, 1 printed, 1 verified, 3 aggregated, 1 rejected (a rejected serial was printed and inspected, never verified)
        var counts = new StatusCounts(2, 1, 1, 3, 1);

        Assert.Equal(8, counts.Reached(SerialNumberStatus.Generated));
        Assert.Equal(6, counts.Reached(SerialNumberStatus.Printed));
        Assert.Equal(4, counts.Reached(SerialNumberStatus.Verified));
        Assert.Equal(3, counts.Reached(SerialNumberStatus.Aggregated));
        Assert.Equal(1, counts.Reached(SerialNumberStatus.Rejected));
    }

    [Fact]
    public void A_completed_order_shows_every_step_full_and_no_rejected_step()
    {
        var counts = new StatusCounts(0, 0, 0, 25, 0);

        Assert.All(
            new[] { SerialNumberStatus.Generated, SerialNumberStatus.Printed, SerialNumberStatus.Verified, SerialNumberStatus.Aggregated },
            status => Assert.Equal(25, counts.Reached(status)));
        Assert.Equal(0, counts.Reached(SerialNumberStatus.Rejected));
    }

    [Fact]
    public void No_serials_count_as_zero_everywhere()
    {
        Assert.Equal(new StatusCounts(0, 0, 0, 0, 0), StatusCounts.From([]));
    }
}

public class Gs1ElementStringTests
{
    [Fact]
    public void Splits_the_element_string_into_its_application_identifiers()
    {
        var ais = Gs1ElementString.Parse("(01)00614141123452(21)0000000012(17)281231(10)DEMO-LOT-1");

        Assert.Equal(["01", "21", "17", "10"], ais.Select(a => a.Ai));
        Assert.Equal("00614141123452", ais[0].Value);
        Assert.Equal("GTIN", ais[0].Meaning);
        Assert.Equal("0000000012", ais[1].Value);
        Assert.Equal("281231", ais[2].Value);
        Assert.Equal("2028-12-31", ais[2].Note);
        Assert.Equal("DEMO-LOT-1", ais[3].Value);
    }

    [Theory]
    [InlineData("280200", "2028-02-29")] // day 00 means the last day of the month (2028 is a leap year)
    [InlineData("281301", null)]
    [InlineData("28123", null)]
    public void Reads_the_expiry_date_of_AI_17(string value, string? expected)
    {
        Assert.Equal(expected, Gs1ElementString.Parse($"(17){value}")[0].Note);
    }

    [Fact]
    public void Text_without_application_identifiers_gives_nothing()
    {
        Assert.Empty(Gs1ElementString.Parse("not an element string"));
    }
}
