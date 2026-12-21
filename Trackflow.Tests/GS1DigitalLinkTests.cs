using Trackflow.Application.GS1;

namespace Trackflow.Tests;

public class GS1DigitalLinkTests
{
    [Fact]
    public void Sgtin_UsesTheCanonicalForm_WithA14DigitGtin()
    {
        Assert.Equal("https://id.gs1.org/01/08690000000012/21/0000000001", GS1DigitalLink.Sgtin("08690000000012", "0000000001"));
    }

    [Fact]
    public void Sgtin_PadsAShorterGtinTo14Digits()
    {
        Assert.Equal("https://id.gs1.org/01/04006381333931/21/7", GS1DigitalLink.Sgtin("4006381333931", "7"));
    }

    [Fact]
    public void Sscc_And_Sgln_UseTheirApplicationIdentifiers()
    {
        Assert.Equal("https://id.gs1.org/00/086900000000000013", GS1DigitalLink.Sscc("086900000000000013"));
        Assert.Equal("https://id.gs1.org/414/8690000000005", GS1DigitalLink.Sgln("8690000000005"));
    }

    [Fact]
    public void EncodeValue_KeepsUnreservedCharactersLiteral()
    {
        Assert.Equal("AZaz09-._~", GS1DigitalLink.EncodeValue("AZaz09-._~"));
    }

    [Fact]
    public void EncodeValue_EncodesEverySymbolOfTheGs1Set82ThatIsNotUnreserved()
    {
        // Symbols of the 82-character set (GS1 General Specifications fig. 7.11-1) besides '-', '.', '_'
        const string symbols = "\"!%&'()*+,/:;<=>?";
        var expected = string.Concat(symbols.Select(c => $"%{(int)c:X2}"));

        Assert.Equal(expected, GS1DigitalLink.EncodeValue(symbols));
        Assert.Equal("%2F", GS1DigitalLink.EncodeValue("/"));
        Assert.Equal("%23", GS1DigitalLink.EncodeValue("#"));
        Assert.Equal("5vs%2A%29%3Ek85Jp3%2Aj7", GS1DigitalLink.EncodeValue("5vs*)>k85Jp3*j7")); // example from CBV 2.0 section 8.2.2
    }

    [Fact]
    public void EncodeValue_EncodesNonAsciiAsPercentEncodedUtf8()
    {
        Assert.Equal("%C3%A9", GS1DigitalLink.EncodeValue("\u00e9"));
    }

    [Fact]
    public void Sgtin_EncodesTheSerial()
    {
        Assert.Equal("https://id.gs1.org/01/08690000000012/21/a%2Fb%23c", GS1DigitalLink.Sgtin("08690000000012", "a/b#c"));
    }
}
