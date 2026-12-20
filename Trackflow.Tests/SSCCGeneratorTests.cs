using Trackflow.Application.GS1;

namespace Trackflow.Tests;

public class SSCCGeneratorTests
{
    [Fact]
    public void GenerateSSCC_ProducesExpectedLayoutAndCheckDigit()
    {
        var sscc = new SSCCGenerator("8690000").GenerateSSCC();

        // extension digit 0 + prefix 8690000 + serial reference 000000001 -> 17 digits.
        // Hand computed check digit: from the right 1x3 + 9x1 (4th digit) + 6x3 + 8x1 = 38 -> 2
        Assert.Equal("086900000000000012", sscc);
        Assert.Equal(18, sscc.Length);
    }

    [Fact]
    public void GenerateSSCC_IsSequentialAndAlwaysValid()
    {
        var generator = new SSCCGenerator("8690000", startingSerial: 95);

        var all = Enumerable.Range(0, 20).Select(_ => generator.GenerateSSCC()).ToList();

        Assert.All(all, s =>
        {
            Assert.Equal(18, s.Length);
            Assert.True(SSCCGenerator.ValidateSSCC(s), s);
        });
        Assert.Equal(all.Count, all.Distinct().Count());
        for (var i = 0; i < all.Count; i++)
            Assert.Equal((95 + i).ToString("D9"), all[i].Substring(8, 9));
    }

    [Fact]
    public void GenerateSSCC_WithExplicitSerial_DoesNotAdvanceTheCounter()
    {
        var generator = new SSCCGenerator("8690000");

        var explicitOne = generator.GenerateSSCC(42);
        var next = generator.GenerateSSCC();

        Assert.Equal("000000042", explicitOne.Substring(8, 9));
        Assert.Equal("000000001", next.Substring(8, 9));
        Assert.True(SSCCGenerator.ValidateSSCC(explicitOne));
    }

    [Theory]
    [InlineData("086900000000000012", true)]
    [InlineData("086900000000000013", false)]  // wrong check digit
    [InlineData("08690000000000001", false)]   // 17 digits
    [InlineData("0869000000000000120", false)] // 19 digits
    [InlineData("08690000000000001X", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ValidateSSCC_ChecksLengthDigitsAndCheckDigit(string? sscc, bool expected)
    {
        Assert.Equal(expected, SSCCGenerator.ValidateSSCC(sscc!));
    }
}
