using System.Xml.Linq;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using ZXing;
using ZXing.Common;
using ZXing.Datamatrix;

namespace Trackflow.Tests;

public class DataMatrixTests
{
    private const char GS = '\u001D';
    private const string Gtin = "04006381333931";
    private static readonly DateTime Expiry = new(2028, 6, 30);

    private readonly GS1Service _gs1 = new();
    private readonly GS1DataMatrixGenerator _generator = new();

    [Fact]
    public void Data_ContainsSingleGsAfterSerial_AndNoneAtTheEnd()
    {
        var data = _gs1.GenerateDataMatrixData(Gtin, "0000000001", Expiry, "LOT2026A");

        Assert.Equal("0104006381333931" + "210000000001" + GS + "17280630" + "10LOT2026A", data);
        Assert.Single(data, GS);
        Assert.NotEqual(GS, data[^1]);
    }

    [Fact]
    public void Data_AgreesWithHumanReadableElementString()
    {
        var data = _gs1.GenerateDataMatrixData("4006381333931", "0000000001", Expiry, "LOT2026A");
        var readable = _gs1.GenerateGS1Barcode("4006381333931", "0000000001", Expiry, "LOT2026A");

        var stripped = readable.Replace("(21)", "21").Replace("(17)", "17").Replace("(10)", "10").Replace("(01)", "01");
        Assert.Equal(stripped, data.Replace(GS.ToString(), "").Replace("(", ""));
        Assert.StartsWith("0104006381333931", data); // short GTIN padded to 14 digits like the readable string
    }

    [Theory]
    [InlineData("", "0000000001", "LOT")]
    [InlineData("0400638133393A", "0000000001", "LOT")]
    [InlineData("040063813339311", "0000000001", "LOT")]
    [InlineData(Gtin, "", "LOT")]
    [InlineData(Gtin, "000000000000000000001", "LOT")] // 21 chars
    [InlineData(Gtin, "SER 1", "LOT")]                 // space is not in the GS1 character set
    [InlineData(Gtin, "SER\u001D1", "LOT")]            // GS inside a value would break the separator
    [InlineData(Gtin, "0000000001", "")]
    [InlineData(Gtin, "0000000001", "LOT#1")]
    [InlineData(Gtin, "0000000001", "LÖT1")]
    public void Data_RejectsValuesThatCannotBeAiValues(string gtin, string serial, string lot)
    {
        Assert.Throws<ArgumentException>(() => _gs1.GenerateDataMatrixData(gtin, serial, Expiry, lot));
    }

    [Fact]
    public void Data_AcceptsTwentyCharactersAndPunctuation()
    {
        var data = _gs1.GenerateDataMatrixData(Gtin, new string('9', 20), Expiry, "A-B/C.1_2");
        Assert.EndsWith("10A-B/C.1_2", data);
    }

    [Fact]
    public void Symbol_RoundTrips_AsGs1DataMatrix()
    {
        var data = _gs1.GenerateDataMatrixData(Gtin, "0000000001", Expiry, "LOT2026A");

        var matrix = _generator.CreateMatrix(data);
        var result = Decode(matrix);

        Assert.NotNull(result);
        Assert.Equal(BarcodeFormat.DATA_MATRIX, result!.BarcodeFormat);

        // ZXing.Net renders the leading FNC1 (flag position) as a GS at the start of the text; every other GS is a separator
        Assert.Equal(GS + data, result.Text);

        // AIM symbology identifier ]d2 = ECC 200 with FNC1 in first position (GS1 DataMatrix); ]d1 would be plain DataMatrix
        Assert.Equal("]d2", result.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);

        // Data codewords (after error correction): leading FNC1 (232), and the separator is an FNC1 codeword
        // (232), not the ASCII 29 character codeword (30)
        var codewords = result.RawBytes.Select(b => (int)b).ToArray();
        Assert.Equal(232, codewords[0]);
        Assert.Equal(2, codewords.Count(c => c == 232));
        Assert.DoesNotContain(30, codewords);
    }

    [Fact]
    public void Symbol_IsSquare_EccLayout()
    {
        var matrix = _generator.CreateMatrix(_gs1.GenerateDataMatrixData(Gtin, "0000000001", Expiry, "LOT2026A"));

        Assert.Equal(matrix.Width, matrix.Height);
    }

    [Fact]
    public void Svg_IsWellFormed_Square_AndHasOneModuleForEveryDarkBit()
    {
        var matrix = _generator.CreateMatrix(_gs1.GenerateDataMatrixData(Gtin, "0000000001", Expiry, "LOT2026A"));
        const int moduleSize = 6;

        var svg = _generator.RenderSvg(matrix, moduleSize);

        var doc = XDocument.Parse(svg);
        var root = doc.Root!;
        var expectedSize = (matrix.Width + 2 * GS1DataMatrixGenerator.QuietZoneModules) * moduleSize;
        Assert.Equal(expectedSize.ToString(), root.Attribute("width")!.Value);
        Assert.Equal(expectedSize.ToString(), root.Attribute("height")!.Value);

        var d = root.Descendants().Single(e => e.Name.LocalName == "path").Attribute("d")!.Value;
        var darkInMatrix = 0;
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
                if (matrix[x, y]) darkInMatrix++;

        Assert.Equal(darkInMatrix, d.Count(c => c == 'M'));
        Assert.True(darkInMatrix > 0);
    }

    [Fact]
    public void Svg_ClampsModuleSize()
    {
        var matrix = _generator.CreateMatrix(_gs1.GenerateDataMatrixData(Gtin, "0000000001", Expiry, "LOT2026A"));
        var modules = matrix.Width + 2 * GS1DataMatrixGenerator.QuietZoneModules;

        var big = XDocument.Parse(_generator.RenderSvg(matrix, 1000)).Root!.Attribute("width")!.Value;
        var small = XDocument.Parse(_generator.RenderSvg(matrix, 0)).Root!.Attribute("width")!.Value;

        Assert.Equal((modules * GS1DataMatrixGenerator.MaxModuleSize).ToString(), big);
        Assert.Equal((modules * GS1DataMatrixGenerator.MinModuleSize).ToString(), small);
    }

    [Fact]
    public async Task Service_ReturnsNull_ForUnknownSerial()
    {
        using var db = new TestDb();
        var service = new DataMatrixService(db.Context, db.GS1, _generator);

        Assert.Null(await service.GetSvgAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Service_ReturnsSymbol_ThatDecodesToTheSerialsGtinSerialExpiryAndLot()
    {
        using var db = new TestDb();
        var dto = await db.CreateWorkOrderAsync(quantity: 2, serialStart: 7, lot: "LOT-A");
        var serial = db.Context.SerialNumbers.Single(s => s.WorkOrderId == dto.Id && s.Serial == "0000000008");
        var service = new DataMatrixService(db.Context, db.GS1, _generator);

        var svg = await service.GetSvgAsync(serial.Id, 4);

        Assert.NotNull(svg);
        XDocument.Parse(svg!);

        // Same matrix the service must have rendered: rebuild from the expected data and compare dark counts
        var expected = _generator.CreateMatrix($"0108690000000012210000000008{GS}17270630" + "10LOT-A");
        Assert.Equal(CountDark(expected), svg!.Count(c => c == 'M'));
        Assert.Equal(svg, _generator.RenderSvg(expected, 4));
    }

    private static int CountDark(BitMatrix m)
    {
        var n = 0;
        for (var y = 0; y < m.Height; y++)
            for (var x = 0; x < m.Width; x++)
                if (m[x, y]) n++;
        return n;
    }

    /// <summary>Decodes the module matrix in memory (quiet zone, scaled up) with ZXing.Net's DataMatrix reader</summary>
    private static Result? Decode(BitMatrix matrix)
    {
        const int scale = 4, quiet = 2;
        var width = (matrix.Width + 2 * quiet) * scale;
        var height = (matrix.Height + 2 * quiet) * scale;
        var luminance = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int mx = x / scale - quiet, my = y / scale - quiet;
                var dark = mx >= 0 && my >= 0 && mx < matrix.Width && my < matrix.Height && matrix[mx, my];
                luminance[y * width + x] = dark ? (byte)0 : (byte)255;
            }
        }

        var source = new RGBLuminanceSource(luminance, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        return new DataMatrixReader().decode(new BinaryBitmap(new GlobalHistogramBinarizer(source)));
    }
}
