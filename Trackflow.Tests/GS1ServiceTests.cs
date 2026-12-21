using Trackflow.Application.GS1;

namespace Trackflow.Tests;

public class GS1ServiceTests
{
    private readonly GS1Service _gs1 = new();

    [Theory]
    [InlineData("4006381333931")]   // GTIN-13
    [InlineData("9780306406157")]   // GTIN-13 (ISBN-13 form)
    [InlineData("036000291452")]    // GTIN-12
    [InlineData("08690000000012")]  // GTIN-14 form of the first seed product
    [InlineData("08690000000029")]  // second seed product
    public void ValidateGTIN_AcceptsValidGtins(string gtin)
    {
        Assert.True(_gs1.ValidateGTIN(gtin));
    }

    [Theory]
    [InlineData("4006381333931")]
    [InlineData("9780306406157")]
    [InlineData("036000291452")]
    public void ValidateGTIN_AcceptsValidGtinsLeftPaddedTo14Digits(string gtin)
    {
        Assert.True(_gs1.ValidateGTIN(gtin.PadLeft(14, '0')));
    }

    [Theory]
    [InlineData("4006381333931")]
    [InlineData("9780306406157")]
    [InlineData("036000291452")]
    public void ValidateGTIN_RejectsAnyWrongCheckDigit(string gtin)
    {
        for (var wrong = 0; wrong <= 9; wrong++)
        {
            if (wrong == gtin[^1] - '0') continue;
            Assert.False(_gs1.ValidateGTIN(gtin[..^1] + wrong));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1234567")]            // too short (7)
    [InlineData("123456789012345")]    // too long (15)
    [InlineData("40063813339A1")]      // non-digit
    [InlineData("4006381 33931")]      // whitespace inside
    [InlineData("-006381333931")]      // sign character
    public void ValidateGTIN_RejectsMalformedInput(string? gtin)
    {
        Assert.False(_gs1.ValidateGTIN(gtin!));
    }

    [Theory]
    [InlineData("400638133393", 1)]
    [InlineData("978030640615", 7)]
    [InlineData("03600029145", 2)]
    // Hand computed: 0869000000001 -> from the right 1x3 + 9x1 + 6x3 + 8x1 = 38 -> check digit 2
    [InlineData("0869000000001", 2)]
    // Same weights, last data digit 2: 2x3 + 9 + 18 + 8 = 41 -> check digit 9
    [InlineData("0869000000002", 9)]
    // The mod-10 routine is shared by GTIN, GLN and SSCC; the GLN entry point passes the digits straight through
    public void CheckDigit_WeightsFromTheRight(string dataDigits, int expected)
    {
        Assert.Equal(expected, _gs1.CalculateGLNCheckDigit(dataDigits));
    }

    [Fact]
    public void CheckDigit_IsIndependentOfLeftPadding()
    {
        Assert.Equal(
            _gs1.CalculateGLNCheckDigit("03600029145"),
            _gs1.CalculateGLNCheckDigit("0000003600029145"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12A4")]
    public void CheckDigit_ThrowsOnNonDigits(string input)
    {
        Assert.Throws<ArgumentException>(() => _gs1.CalculateGLNCheckDigit(input));
    }

    [Fact]
    public void GenerateGS1Barcode_UsesElementStringFormat()
    {
        var result = _gs1.GenerateGS1Barcode("8690000000012", "0000000001", new DateTime(2026, 12, 31), "LOT001");

        // GTIN is padded to 14 digits, expiry is yyMMdd
        Assert.Equal("(01)08690000000012(21)0000000001(17)261231(10)LOT001", result);
    }

    [Fact]
    public void GenerateGS1Barcode_KeepsAlreadyPaddedGtin()
    {
        var result = _gs1.GenerateGS1Barcode("08690000000012", "5", new DateTime(2027, 1, 5), "L1");

        Assert.Equal("(01)08690000000012(21)5(17)270105(10)L1", result);
    }

    [Fact]
    public void GenerateGLN_ProducesValid13DigitGlnWith869Prefix()
    {
        for (var i = 0; i < 100; i++)
        {
            var gln = _gs1.GenerateGLN();

            Assert.Equal(13, gln.Length);
            Assert.StartsWith("869", gln);
            Assert.True(_gs1.ValidateGLN(gln), gln);
        }
    }

    [Theory]
    // Hand computed: 869000000000 -> from the right 8x1 + 6x3 + 9x1 = 35 -> check digit 5
    [InlineData("869000000000", 5)]
    public void CalculateGLNCheckDigit_MatchesHandComputedValue(string data, int expected)
    {
        Assert.Equal(expected, _gs1.CalculateGLNCheckDigit(data));
    }

    [Theory]
    [InlineData("8690000000005", true)]
    [InlineData("8690000000001", false)]   // the old (invalid) seed value
    [InlineData("4006381333931", true)]    // any valid 13-digit GS1 number passes
    [InlineData("869000000000", false)]    // 12 digits
    [InlineData("86900000000050", false)]  // 14 digits
    [InlineData("86900000000A5", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ValidateGLN_ChecksLengthDigitsAndCheckDigit(string? gln, bool expected)
    {
        Assert.Equal(expected, _gs1.ValidateGLN(gln!));
    }
}
