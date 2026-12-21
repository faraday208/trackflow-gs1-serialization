using Microsoft.EntityFrameworkCore;
using Trackflow.Application.GS1;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class ZplSsccLabelTests
{
    private static readonly DateTime Expiry = new(2028, 6, 30);

    private static string ValidSscc() => new SSCCGenerator("0869000", 1).GenerateSSCC();

    private static string Pallet(string sscc, int count = 3, string company = "Acme Pharma", string product = "Demo Tablets 20mg", string lot = "LOT2026A")
        => ZplSsccLabelGenerator.Generate(sscc, PackingUnitType.Pallet, count, company, product, lot, Expiry);

    [Fact]
    public void Label_ContainsExactlyOneFormat_SizedForFourBySixInches()
    {
        var zpl = Pallet(ValidSscc());

        Assert.Equal(1, Count(zpl, "^XA"));
        Assert.Equal(1, Count(zpl, "^XZ"));
        Assert.Contains("^PW812\n", zpl);
        Assert.Contains("^LL1218\n", zpl);
        Assert.Contains("^CI28\n", zpl);
    }

    [Fact]
    public void Barcode_IsGs1128_StartCodeC_Fnc1_Ai00_AndTheExactSscc()
    {
        var sscc = ValidSscc();
        var zpl = Pallet(sscc);

        // ^BC o,h,f,g,e,m: normal, 300 dots, no interpretation line, not above, no UCC check digit, mode N
        Assert.Contains($"^BCN,300,N,N,N,N^FD>;>800{sscc}^FS", zpl);
        Assert.Equal(1, Count(zpl, ">8"));
        Assert.Equal(1, Count(zpl, ">;"));
        Assert.Equal(18, sscc.Length);
    }

    [Fact]
    public void SsccAppearsInClearText_AsTitleDigitsAndInterpretationLine()
    {
        var sscc = ValidSscc();
        var zpl = Pallet(sscc);

        Assert.Contains("^FDSSCC^FS", zpl);
        Assert.Contains($"^FD{sscc}^FS", zpl);
        Assert.Contains($"^FD(00) {sscc}^FS", zpl);
    }

    [Fact]
    public void Pallet_ShowsBoxCount_Box_ShowsItemCount()
    {
        var sscc = ValidSscc();

        Assert.Contains("^FDPallet - 3 boxes^FS", Pallet(sscc, 3));
        Assert.Contains("^FDPallet - 1 box^FS", Pallet(sscc, 1));
        Assert.Contains("^FDBox - 10 items^FS",
            ZplSsccLabelGenerator.Generate(sscc, PackingUnitType.Box, 10, "C", "P", "L", Expiry));
        Assert.Contains("^FDBox - 1 item^FS",
            ZplSsccLabelGenerator.Generate(sscc, PackingUnitType.Box, 1, "C", "P", "L", Expiry));
    }

    [Fact]
    public void TextBlock_ContainsCompanyProductLotAndExpiry()
    {
        var zpl = Pallet(ValidSscc());

        Assert.Contains("^FDAcme Pharma^FS", zpl);
        Assert.Contains("^FDDemo Tablets 20mg^FS", zpl);
        Assert.Contains("^FDLot: LOT2026A^FS", zpl);
        Assert.Contains("^FDExpiry: 2028-06-30^FS", zpl);
    }

    [Fact]
    public void EmptyLot_OmitsTheLotLine()
    {
        var zpl = Pallet(ValidSscc(), lot: " ");

        Assert.DoesNotContain("Lot:", zpl);
    }

    [Fact]
    public void Names_ControlCharactersAreNeutralised()
    {
        var zpl = Pallet(ValidSscc(), company: "Evil^FS^XZ~DG\r\nCo\t", product: "P^XZ", lot: "L~1");

        Assert.Equal(1, Count(zpl, "^XZ"));
        Assert.DoesNotContain('~', zpl);
        Assert.Contains("^FDEvil\\5EFS\\5EXZ\\7EDG  Co^FS", zpl);
        Assert.Contains("^FDLot: L\\7E1^FS", zpl);

        foreach (var line in zpl.TrimEnd('\n').Split('\n'))
            Assert.StartsWith("^", line);
        Assert.DoesNotContain("\r", zpl);
        Assert.DoesNotContain("\t", zpl);
    }

    [Fact]
    public void Names_AreTruncatedToTheLabelWidth()
    {
        var zpl = Pallet(ValidSscc(), company: new string('X', 100));

        Assert.Contains($"^FD{new string('X', ZplLabelGenerator.MaxProductNameLength)}^FS", zpl);
        Assert.DoesNotContain(new string('X', ZplLabelGenerator.MaxProductNameLength + 1), zpl);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("000860000000000010")]   // wrong check digit
    [InlineData("00086000000000001>")]   // not digits: would inject barcode invocation codes
    [InlineData("0008600000000000123")]  // 19 digits
    public void Generate_RejectsAnythingThatIsNotAValidSscc(string sscc)
    {
        Assert.Throws<ArgumentException>(() => Pallet(sscc));
    }

    [Fact]
    public void Generate_RejectsNullSscc()
    {
        Assert.Throws<ArgumentException>(() => Pallet(null!));
    }

    [Fact]
    public async Task Service_ReturnsNull_ForUnknownPackingUnit()
    {
        using var db = new TestDb();

        Assert.Null(await db.Aggregation.GetLabelZplAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Service_PalletLabel_HasItsSsccBoxCountAndWorkOrderData()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, boxCapacity: 10, palletCapacity: 2, lot: "LOT-A");
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var pallet = await db.Context.PackingUnits.FirstAsync(p => p.Type == PackingUnitType.Pallet && p.Children.Count == 2);
        var company = await db.Context.Customers.Select(c => c.CompanyName).SingleAsync();

        var zpl = await db.Aggregation.GetLabelZplAsync(pallet.Id);

        Assert.NotNull(zpl);
        Assert.Contains($"^FD>;>800{pallet.SSCC}^FS", zpl);
        Assert.Contains($"^FD(00) {pallet.SSCC}^FS", zpl);
        Assert.Contains("^FDPallet - 2 boxes^FS", zpl);
        Assert.Contains("^FDLot: LOT-A^FS", zpl);
        Assert.Contains("^FDExpiry: 2027-06-30^FS", zpl);
        Assert.Contains("^FDDemo Product 1^FS", zpl);
        Assert.Contains($"^FD{ZplLabelGenerator.EscapeField(company)}^FS", zpl);
    }

    [Fact]
    public async Task Service_BoxLabel_ShowsItemCount_AndItsOwnSscc()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(quantity: 25, boxCapacity: 10, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var boxes = await db.Context.PackingUnits.Where(p => p.Type == PackingUnitType.Box).ToListAsync();
        var smallBox = boxes.Single(b => db.Context.SerialNumbers.Count(s => s.PackingUnitId == b.Id) == 5);

        var zpl = await db.Aggregation.GetLabelZplAsync(smallBox.Id);

        Assert.Contains("^FDBox - 5 items^FS", zpl);
        Assert.Contains($"^FD>;>800{smallBox.SSCC}^FS", zpl);
    }

    private static int Count(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            n++;
        return n;
    }
}
