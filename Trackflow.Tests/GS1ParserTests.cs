using Trackflow.Application.GS1;
using Trackflow.Shared.DTOs;

namespace Trackflow.Tests;

public class GS1ParserTests
{
    private const char GS = '\u001D';
    private const string Gtin = "04006381333931";
    private const string Sscc = "376104250021234569";

    private readonly GS1Parser _parser = new(new FixedTimeProvider(2026));

    private sealed class FixedTimeProvider(int year) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(year, 12, 21, 0, 0, 0, TimeSpan.Zero);
    }

    private static GS1ElementDto Single(GS1ParseResult result, string ai) => result.Elements.Single(e => e.Ai == ai);

    [Fact]
    public void Bracketed_ParsesAllSupportedElements_InOrder()
    {
        var result = _parser.Parse($"(01){Gtin}(21)0000000001(17)280630(10)LOT2026A");

        Assert.True(result.Valid);
        Assert.Equal(["01", "21", "17", "10"], result.Elements.Select(e => e.Ai));
        Assert.Equal(["GTIN", "SERIAL", "USE BY OR EXPIRY", "BATCH/LOT"], result.Elements.Select(e => e.Title));
        Assert.Equal([Gtin, "0000000001", "280630", "LOT2026A"], result.Elements.Select(e => e.Value));
        Assert.All(result.Elements, e => Assert.True(e.Valid));
        Assert.All(result.Elements, e => Assert.Null(e.Error));
        Assert.Equal("2028-06-30", Single(result, "17").Date);
        Assert.Null(Single(result, "01").Date);
    }

    [Fact]
    public void Raw_ParsesScannerData_WithGsAfterVariableField()
    {
        var result = _parser.Parse($"{Gtin.Insert(0, "01")}210000000001{GS}17280630{"10LOT2026A"}");

        Assert.True(result.Valid);
        Assert.Equal([Gtin, "0000000001", "280630", "LOT2026A"], result.Elements.Select(e => e.Value));
    }

    [Theory]
    [InlineData("]d2")]
    [InlineData("]C1")]
    [InlineData("]Q3")]
    [InlineData("")]
    [InlineData("]d2" + "\u001D")]
    [InlineData("\u001D")]
    public void Raw_ToleratesSymbologyIdentifierAndLeadingGs(string prefix)
    {
        var result = _parser.Parse($"{prefix}01{Gtin}21ABC{GS}10LOT1");

        Assert.True(result.Valid);
        Assert.Equal(["01", "21", "10"], result.Elements.Select(e => e.Ai));
        Assert.Equal("ABC", Single(result, "21").Value);
    }

    [Fact]
    public void Raw_VariableFieldAtEndOfData_NeedsNoTerminator()
    {
        var result = _parser.Parse("]d210LOT1");

        Assert.Equal("LOT1", Assert.Single(result.Elements).Value);
    }

    [Fact]
    public void Raw_ToleratesGsAfterFixedLengthField()
    {
        var result = _parser.Parse($"01{Gtin}{GS}10LOT1");

        Assert.Equal(["01", "10"], result.Elements.Select(e => e.Ai));
    }

    [Fact]
    public void Bracketed_AcceptsSymbologyIdentifier()
    {
        var result = _parser.Parse($"]d2(01){Gtin}");

        Assert.Equal(Gtin, Assert.Single(result.Elements).Value);
    }

    [Fact]
    public void Sscc_And_ProductionDate_AreSupported()
    {
        var result = _parser.Parse($"(00){Sscc}(11)261231");

        Assert.True(result.Valid);
        Assert.Equal("SSCC", Single(result, "00").Title);
        Assert.Equal("PROD DATE", Single(result, "11").Title);
        Assert.Equal("2026-12-31", Single(result, "11").Date);
    }

    [Fact]
    public void ProducedByTheGenerator_ParsesBackToTheSameValues()
    {
        var gs1 = new GS1Service();
        var data = gs1.GenerateDataMatrixData("4006381333931", "SER-9", new DateTime(2028, 6, 30), "L/1");

        var raw = _parser.Parse("]d2" + data);
        var bracketed = _parser.Parse(gs1.GenerateGS1Barcode("4006381333931", "SER-9", new DateTime(2028, 6, 30), "L/1"));

        Assert.Equal(raw.Elements.Select(e => (e.Ai, e.Value)), bracketed.Elements.Select(e => (e.Ai, e.Value)));
        Assert.Equal(Gtin, Single(raw, "01").Value);
    }

    [Theory]
    [InlineData("01" + Gtin)]
    [InlineData("00" + Sscc)]
    public void CheckDigit_Valid(string raw)
    {
        Assert.True(_parser.Parse(raw).Valid);
    }

    [Fact]
    public void CheckDigit_MismatchOnGtin_IsReportedOnTheElement()
    {
        var result = _parser.Parse("(01)04006381333932(10)LOT");

        Assert.False(result.Valid);
        var gtin = Single(result, "01");
        Assert.False(gtin.Valid);
        Assert.Equal("Check digit mismatch: expected 1", gtin.Error);
        Assert.Equal("04006381333932", gtin.Value);
        Assert.True(Single(result, "10").Valid);
    }

    [Fact]
    public void CheckDigit_MismatchOnSscc_IsReportedOnTheElement()
    {
        var result = _parser.Parse("(00)376104250021234560");

        Assert.False(result.Valid);
        Assert.Equal("Check digit mismatch: expected 9", Single(result, "00").Error);
    }

    [Theory]
    [InlineData("280630", "2028-06-30")]
    [InlineData("280600", "2028-06-30")]  // DD = 00: last day of the month
    [InlineData("280200", "2028-02-29")]  // leap year
    [InlineData("270200", "2027-02-28")]
    [InlineData("281200", "2028-12-31")]
    [InlineData("280229", "2028-02-29")]
    [InlineData("260101", "2026-01-01")]
    public void Date_Valid(string yymmdd, string iso)
    {
        var element = _parser.Parse($"(17){yymmdd}").Elements.Single();

        Assert.True(element.Valid);
        Assert.Equal(iso, element.Date);
    }

    [Theory]
    [InlineData("281300")] // month 13
    [InlineData("280001")] // month 0
    [InlineData("280631")] // June has 30 days
    [InlineData("270229")] // not a leap year
    [InlineData("280232")]
    public void Date_Invalid_IsReportedOnTheElement(string yymmdd)
    {
        var result = _parser.Parse($"(17){yymmdd}");

        var element = result.Elements.Single();
        Assert.False(result.Valid);
        Assert.False(element.Valid);
        Assert.NotNull(element.Error);
        Assert.Null(element.Date);
    }

    [Theory]
    [InlineData(2026, "26", "2026")]
    [InlineData(2026, "76", "2076")] // +50 stays in the current century
    [InlineData(2026, "77", "1977")] // +51 is the previous century
    [InlineData(2026, "99", "1999")]
    [InlineData(2070, "10", "2110")] // -60 is the next century
    [InlineData(2070, "20", "2120")] // -50 is the next century (boundary)
    [InlineData(2070, "21", "2021")] // -49 is the current century
    public void Date_CenturyFollowsTheGs1SlidingWindow(int currentYear, string yy, string expectedYear)
    {
        var parser = new GS1Parser(new FixedTimeProvider(currentYear));

        var element = parser.Parse($"(17){yy}0615").Elements.Single();

        Assert.StartsWith(expectedYear, element.Date);
    }

    [Fact]
    public void VariableField_WithCharactersOutsideTheGs1CharacterSet_IsReportedOnTheElement()
    {
        var result = _parser.Parse("(10)LOT 1");

        Assert.False(result.Valid);
        Assert.False(result.Elements.Single().Valid);
        Assert.Equal("LOT 1", result.Elements.Single().Value);
    }

    [Fact]
    public void VariableField_OfTwentyCharacters_IsAccepted()
    {
        var value = new string('9', 20);

        Assert.Equal(value, _parser.Parse($"21{value}").Elements.Single().Value);
    }

    [Theory]
    [InlineData("(99)ABC", "'99'", "position 0")]
    [InlineData("99ABC", "'99'", "position 0")]
    [InlineData("0104006381333931" + "30" + "12", "'30'", "position 16")]
    [InlineData("(01)04006381333931(240)X", "'240'", "position 18")]
    public void UnknownAi_IsRejected_NamingAiAndPosition(string data, string ai, string position)
    {
        var ex = Assert.Throws<ArgumentException>(() => _parser.Parse(data));

        Assert.Contains(ai, ex.Message);
        Assert.Contains(position, ex.Message);
    }

    [Theory]
    [InlineData("0104006381333")]               // GTIN cut short
    [InlineData("01")]                          // no value at all
    [InlineData("(01)0400638133393")]           // 13 digits in bracketed form
    [InlineData("(17)2806")]
    [InlineData("0104006381333931" + "1728")]   // expiry cut short
    public void TruncatedFixedField_IsRejected(string data)
    {
        Assert.Throws<ArgumentException>(() => _parser.Parse(data));
    }

    [Fact]
    public void TruncatedFixedField_MessageSaysTruncated()
    {
        var ex = Assert.Throws<ArgumentException>(() => _parser.Parse("0104006381333"));

        Assert.Contains("truncated", ex.Message);
    }

    [Theory]
    [InlineData("0104006381333A31")]
    [InlineData("(01)0400638133393X")]
    [InlineData("1728O630")]
    public void NonDigitInNumericField_IsRejected(string data)
    {
        var ex = Assert.Throws<ArgumentException>(() => _parser.Parse(data));

        Assert.Contains("digits", ex.Message);
    }

    [Fact]
    public void VariableFieldOverTwentyCharacters_IsRejected_RawAndBracketed()
    {
        var tooLong = new string('A', 21);

        var raw = Assert.Throws<ArgumentException>(() => _parser.Parse($"21{tooLong}"));
        var withMissingGs = Assert.Throws<ArgumentException>(() => _parser.Parse($"21{new string('1', 10)}17280630{tooLong[..11]}"));
        var bracketed = Assert.Throws<ArgumentException>(() => _parser.Parse($"(21){tooLong}"));

        Assert.Contains("20 characters", raw.Message);
        Assert.Contains("GS", withMissingGs.Message);
        Assert.Contains("20 characters", bracketed.Message);
    }

    [Theory]
    [InlineData("(10)A(10)B")]
    [InlineData("10A" + "\u001D" + "10B")]
    public void DuplicateAi_IsRejected(string data)
    {
        var ex = Assert.Throws<ArgumentException>(() => _parser.Parse(data));

        Assert.Contains("AI 10", ex.Message);
        Assert.Contains("more than once", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("]d2")]
    [InlineData("\u001D")]
    public void EmptyData_IsRejected(string? data)
    {
        Assert.Throws<ArgumentException>(() => _parser.Parse(data));
    }

    [Theory]
    [InlineData("(21)")]
    [InlineData("(10)(21)A")]
    [InlineData("10" + "\u001D" + "21A")]
    public void EmptyVariableValue_IsRejected(string data)
    {
        Assert.Throws<ArgumentException>(() => _parser.Parse(data));
    }

    [Theory]
    [InlineData("]e0010400638133393")]
    [InlineData("(01")]
    [InlineData("(0A)123")]
    [InlineData("ABC")]
    [InlineData("0")]
    [InlineData("(10)A junk (")]
    public void MalformedStructure_IsRejected(string data)
    {
        Assert.Throws<ArgumentException>(() => _parser.Parse(data));
    }

    [Fact]
    public void DefaultConstructor_UsesTheSystemClock()
    {
        var element = new GS1Parser().Parse("(17)300630").Elements.Single();

        Assert.Equal("2030-06-30", element.Date);
    }
}
