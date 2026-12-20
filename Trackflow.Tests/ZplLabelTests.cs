using Trackflow.Application.GS1;
using Trackflow.Application.Services;

namespace Trackflow.Tests;

public class ZplLabelTests
{
    private const string Gtin = "04006381333931";
    private static readonly DateTime Expiry = new(2028, 6, 30);

    private readonly ZplLabelGenerator _generator = new(new GS1Service());

    [Fact]
    public void Label_ContainsExactlyOneFormat_SizedForFiftyByThirtyMillimetres()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT2026A", "Demo Tablets 20mg");

        Assert.Equal(1, Count(zpl, "^XA"));
        Assert.Equal(1, Count(zpl, "^XZ"));
        Assert.Contains("^PW400\n", zpl);
        Assert.Contains("^LL240\n", zpl);
    }

    [Fact]
    public void DataMatrix_UsesEcc200_WithExplicitEscapeCharacter_AndFnc1AtStartAndAfterSerial()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT2026A", "Demo Tablets 20mg");

        // ^BX o,h,s,c,r,f,g,a: normal orientation, 5 dots, quality 200, escape '#', square
        Assert.Contains("^BXN,5,200,,,,#,1^FD", zpl);
        Assert.Contains("^FD#10104006381333931210000000001#117280630" + "10LOT2026A^FS", zpl);
    }

    [Fact]
    public void DataMatrix_HasNoRawGsCharacter_AndOnlyTwoFnc1Escapes()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT2026A", "Demo Tablets 20mg");

        Assert.DoesNotContain('\u001D', zpl);
        Assert.Equal(2, Count(zpl, "#1"));
    }

    [Fact]
    public void ShortGtin_IsPaddedLikeTheSvgSymbol()
    {
        var zpl = _generator.Generate("4006381333931", "1", Expiry, "L", "P");

        Assert.Contains("^FD#10104006381333931211#117280630" + "10L^FS", zpl);
        Assert.Contains("(01) 04006381333931", zpl);
    }

    [Fact]
    public void HumanReadableLines_AreEscapedAndPresent()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT2026A", "Demo Tablets 20mg");

        Assert.Contains("^FD(01) 04006381333931^FS", zpl);
        Assert.Contains("^FD(21) 0000000001^FS", zpl);
        Assert.Contains("^FD(17) 280630^FS", zpl);
        Assert.Contains("^FD(10) LOT2026A^FS", zpl);
        Assert.Contains("^FDDemo Tablets 20mg^FS", zpl);
        Assert.Equal(5, Count(zpl, "^FH\\^FD"));
    }

    [Fact]
    public void ProductName_ControlCharactersAreNeutralised()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT", "Evil^FS^XZ~DG\\5E\r\nL2\t");

        // Only the real format delimiters remain: one ^XA, one ^XZ, and no ~ command prefix anywhere
        Assert.Equal(1, Count(zpl, "^XZ"));
        Assert.DoesNotContain('~', zpl);
        Assert.Contains("^FDEvil\\5EFS\\5EXZ\\7EDG\\5C5E  L2^FS", zpl);

        // Every command of the label starts a new line; the name could not smuggle in a newline
        foreach (var line in zpl.TrimEnd('\n').Split('\n'))
            Assert.StartsWith("^", line);
        Assert.DoesNotContain("\r", zpl);
        Assert.DoesNotContain("\t", zpl);
    }

    [Fact]
    public void ProductName_IsTruncatedToTheLabelWidth()
    {
        var zpl = _generator.Generate(Gtin, "0000000001", Expiry, "LOT", new string('X', 100));

        Assert.Contains($"^FD{new string('X', ZplLabelGenerator.MaxProductNameLength)}^FS", zpl);
        Assert.DoesNotContain(new string('X', ZplLabelGenerator.MaxProductNameLength + 1), zpl);
    }

    [Fact]
    public void ProductName_Empty_OmitsTheLine()
    {
        var withName = _generator.Generate(Gtin, "0000000001", Expiry, "LOT", "Name");
        var without = _generator.Generate(Gtin, "0000000001", Expiry, "LOT", "  ");

        Assert.Equal(5, Count(withName, "^FH\\"));
        Assert.Equal(4, Count(without, "^FH\\"));
    }

    [Theory]
    [InlineData("a^b", "a\\5Eb")]
    [InlineData("a~b", "a\\7Eb")]
    [InlineData("a\\b", "a\\5Cb")]
    [InlineData("a\nb\rc\u0000d", "a b c d")]
    [InlineData("Kalem 5 mg Ç", "Kalem 5 mg Ç")]
    public void EscapeField_Cases(string input, string expected)
    {
        Assert.Equal(expected, ZplLabelGenerator.EscapeField(input));
    }

    [Theory]
    [InlineData("", "0000000001", "LOT")]
    [InlineData(Gtin, "", "LOT")]
    [InlineData(Gtin, "SER#1", "LOT")]   // '#' is the escape character and not in the GS1 character set
    [InlineData(Gtin, "SER^1", "LOT")]
    [InlineData(Gtin, "0000000001", "LOT~1")]
    [InlineData(Gtin, "0000000001", "L\u001DT")]
    public void Generate_RejectsValuesThatCannotBeEncoded(string gtin, string serial, string lot)
    {
        Assert.Throws<ArgumentException>(() => _generator.Generate(gtin, serial, Expiry, lot, "P"));
    }

    [Fact]
    public void UnderscoreInSerial_IsLiteralBarcodeData_NotAnEscape()
    {
        var zpl = _generator.Generate(Gtin, "A_1", Expiry, "L_2", "P");

        Assert.Contains("21A_1#1", zpl);
        Assert.Contains("10L_2^FS", zpl);
    }

    [Fact]
    public async Task Service_ReturnsNull_ForUnknownSerial()
    {
        using var db = new TestDb();
        var service = new DataMatrixService(db.Context, db.GS1, new GS1DataMatrixGenerator());

        Assert.Null(await service.GetZplAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Service_BuildsLabelFromGtinSerialExpiryLotAndProductName()
    {
        using var db = new TestDb();
        var dto = await db.CreateWorkOrderAsync(quantity: 2, serialStart: 7, lot: "LOT-A");
        var serial = db.Context.SerialNumbers.Single(s => s.WorkOrderId == dto.Id && s.Serial == "0000000008");
        var service = new DataMatrixService(db.Context, db.GS1, new GS1DataMatrixGenerator());

        var zpl = await service.GetZplAsync(serial.Id);

        Assert.NotNull(zpl);
        Assert.Contains("^FD#101086900000000122100000000" + "08#117270630" + "10LOT-A^FS", zpl);
        Assert.Contains("^FD(21) 0000000008^FS", zpl);
        Assert.Contains("^FDDemo Product 1^FS", zpl);
        Assert.Equal(db.GS1.GenerateDataMatrixData("08690000000012", "0000000008", new DateTime(2027, 6, 30), "LOT-A")
            .Replace("\u001D", "#1").Insert(0, "#1"), Between(zpl!, "^BXN,5,200,,,,#,1^FD", "^FS"));
    }

    private static string Between(string text, string start, string end)
    {
        var s = text.IndexOf(start, StringComparison.Ordinal) + start.Length;
        return text[s..text.IndexOf(end, s, StringComparison.Ordinal)];
    }

    private static int Count(string text, string needle)
    {
        var n = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + needle.Length, StringComparison.Ordinal))
            n++;
        return n;
    }
}
