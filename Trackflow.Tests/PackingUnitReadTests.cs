using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using Trackflow.Application.GS1;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>The read endpoints for one box or pallet: GET /api/packing-units/{id} and its GS1-128 barcode.</summary>
public class PackingUnitReadTests
{
    private const string UnknownProblem = "Packing unit not found";

    private static async Task<(WorkOrderDetailDto Detail, PackingUnitDto Pallet)> AggregatedAsync(HttpClient client, int quantity = 5, int boxCapacity = 2, int palletCapacity = 2)
    {
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity, boxCapacity, palletCapacity);
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        var detail = await DetailAsync(client, wo.Id);
        return (detail, detail.PackingUnits.First());
    }

    // --- GET /api/packing-units/{id} ---

    [Fact]
    public async Task GetBox_ReturnsItsSsccParentWorkOrderAndSerials()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (detail, pallet) = await AggregatedAsync(client);
        var box = pallet.Children.First();

        var dto = await client.GetJsonAsync<PackingUnitDetailDto>($"/api/packing-units/{box.Id}");

        Assert.NotNull(dto);
        Assert.Equal(box.Id, dto!.Id);
        Assert.Equal(PackingUnitType.Box, dto.Type);
        Assert.Equal(box.SSCC, dto.SSCC);
        Assert.Equal(pallet.Id, dto.ParentId);
        Assert.Equal(detail.Id, dto.WorkOrderId);
        Assert.Equal(box.ItemCount, dto.ItemCount);
        Assert.Empty(dto.Children);
        Assert.Equal(dto.ItemCount, dto.SerialNumbers.Count);
        Assert.All(dto.SerialNumbers, s =>
        {
            Assert.Equal(box.Id, s.PackingUnitId);
            Assert.Equal(SerialNumberStatus.Aggregated, s.Status);
            Assert.StartsWith("(01)", s.GS1Barcode);
        });
        Assert.Equal(dto.SerialNumbers.Select(s => s.Serial).Order(), dto.SerialNumbers.Select(s => s.Serial));
    }

    [Fact]
    public async Task GetPallet_ReturnsItsBoxes_InTheShapeOfTheDetailChildren()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (detail, pallet) = await AggregatedAsync(client, quantity: 5, boxCapacity: 2, palletCapacity: 2);

        var dto = await client.GetJsonAsync<PackingUnitDetailDto>($"/api/packing-units/{pallet.Id}");

        Assert.NotNull(dto);
        Assert.Equal(PackingUnitType.Pallet, dto!.Type);
        Assert.Null(dto.ParentId);
        Assert.Equal(detail.Id, dto.WorkOrderId);
        Assert.Equal(pallet.ItemCount, dto.ItemCount);
        Assert.Empty(dto.SerialNumbers);
        Assert.Equal(pallet.Children.Count, dto.Children.Count);
        Assert.Equal(pallet.Children.Select(c => c.Id).Order(), dto.Children.Select(c => c.Id).Order());
        foreach (var child in dto.Children)
        {
            var expected = pallet.Children.Single(c => c.Id == child.Id);
            Assert.Equal(expected.SSCC, child.SSCC);
            Assert.Equal(expected.ItemCount, child.ItemCount);
            Assert.Equal(pallet.Id, child.ParentId);
        }
    }

    [Fact]
    public async Task GetPackingUnit_JsonUsesCamelCaseAndEnumNames()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (_, pallet) = await AggregatedAsync(client);

        using var body = JsonDocument.Parse(await client.GetStringAsync($"/api/packing-units/{pallet.Id}"));

        var root = body.RootElement;
        Assert.Equal("Pallet", root.GetProperty("type").GetString());
        Assert.Equal(18, root.GetProperty("sscc").GetString()!.Length);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("parentId").ValueKind);
        Assert.True(root.TryGetProperty("workOrderId", out _));
        Assert.True(root.TryGetProperty("itemCount", out _));
        Assert.True(root.GetProperty("children").GetArrayLength() > 0);
        Assert.Equal(0, root.GetProperty("serialNumbers").GetArrayLength());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/barcode.svg")]
    public async Task UnknownPackingUnit_Is404ProblemJson(string suffix)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/packing-units/{Guid.NewGuid()}{suffix}");

        Assert.Equal(UnknownProblem, await ProblemDetailAsync(response, HttpStatusCode.NotFound));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/barcode.svg")]
    public async Task AfterReset_ThePackingUnitIsGone(string suffix)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (detail, pallet) = await AggregatedAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/packing-units/{pallet.Id}{suffix}")).StatusCode);

        await client.PostAsync($"/api/workorders/{detail.Id}/reset", null);

        Assert.Equal(UnknownProblem, await ProblemDetailAsync(await client.GetAsync($"/api/packing-units/{pallet.Id}{suffix}"), HttpStatusCode.NotFound));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/barcode.svg")]
    public async Task WhenTheWorkOrderIsDeleted_ThePackingUnitIsGone(string suffix)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (detail, pallet) = await AggregatedAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/workorders/{detail.Id}")).StatusCode);

        Assert.Equal(UnknownProblem, await ProblemDetailAsync(await client.GetAsync($"/api/packing-units/{pallet.Id}{suffix}"), HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task GetPackingUnit_NeedsNoApiKey()
    {
        using var factory = new ApiFactory("a-key", "Production");
        using var client = factory.CreateClient();
        var wo = await SeedAggregatedAsync(factory);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/packing-units/{wo}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/packing-units/{wo}/barcode.svg")).StatusCode);
    }

    private static async Task<Guid> SeedAggregatedAsync(ApiFactory factory)
    {
        using var writer = factory.CreateClient();
        writer.DefaultRequestHeaders.Add("X-Api-Key", "a-key");
        var (_, pallet) = await AggregatedAsync(writer);
        return pallet.Id;
    }

    // --- GET /api/packing-units/{id}/barcode.svg ---

    [Fact]
    public async Task Barcode_IsASelfContainedScalableSvg_WithoutText()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (_, pallet) = await AggregatedAsync(client);

        var response = await client.GetAsync($"/api/packing-units/{pallet.Id}/barcode.svg");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/svg+xml", response.Content.Headers.ContentType?.MediaType);
        var svg = XDocument.Parse(await response.Content.ReadAsStringAsync()).Root!;
        XNamespace ns = "http://www.w3.org/2000/svg";
        Assert.Equal(ns + "svg", svg.Name);
        var viewBox = svg.Attribute("viewBox")!.Value.Split(' ');
        Assert.Equal(svg.Attribute("width")!.Value, viewBox[2]);
        Assert.Equal(svg.Attribute("height")!.Value, viewBox[3]);
        Assert.Equal("#fff", svg.Element(ns + "rect")!.Attribute("fill")!.Value);
        Assert.Equal("#000", svg.Element(ns + "path")!.Attribute("fill")!.Value);
        Assert.Empty(svg.Descendants(ns + "text"));
    }

    [Fact]
    public async Task Barcode_ModuleWidth_ScalesTheImageAndIsClamped()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (_, pallet) = await AggregatedAsync(client);

        async Task<int> WidthAsync(string query)
        {
            var svg = XDocument.Parse(await client.GetStringAsync($"/api/packing-units/{pallet.Id}/barcode.svg{query}")).Root!;
            return int.Parse(svg.Attribute("width")!.Value);
        }

        var normal = await WidthAsync("");
        Assert.Equal(normal, await WidthAsync("?moduleWidth=2"));
        Assert.Equal(normal * 2, await WidthAsync("?moduleWidth=4"));
        Assert.Equal(normal / 2, await WidthAsync("?moduleWidth=0"));
        Assert.Equal(normal * 5, await WidthAsync("?moduleWidth=999"));
    }

    [Fact]
    public async Task Barcode_OfABoxAndOfAPallet_EncodeTheirOwnSscc()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var (_, pallet) = await AggregatedAsync(client);
        var box = pallet.Children.First();
        var generator = new GS1128BarcodeGenerator();

        Assert.Equal(generator.GenerateSsccSvg(box.SSCC), await client.GetStringAsync($"/api/packing-units/{box.Id}/barcode.svg"));
        Assert.Equal(generator.GenerateSsccSvg(pallet.SSCC), await client.GetStringAsync($"/api/packing-units/{pallet.Id}/barcode.svg"));
        Assert.NotEqual(box.SSCC, pallet.SSCC);
    }

    // --- GS1-128 encoding (decoded, not assumed) ---

    [Theory]
    [InlineData("0614141", 1)]
    [InlineData("4006381", 123456789)]
    public void Matrix_DecodesAsGs1128_WithFnc1InFirstPosition_AndAiZeroZeroPlusSscc(string prefix, int reference)
    {
        var sscc = new SSCCGenerator(prefix, reference).GenerateSSCC();
        var matrix = new GS1128BarcodeGenerator().CreateSsccMatrix(sscc);

        var result = Decode(matrix);

        Assert.NotNull(result);
        Assert.Equal(BarcodeFormat.CODE_128, result!.BarcodeFormat);
        Assert.Equal("00" + sscc, result.Text);
        // AIM symbology identifier ]C1 = Code 128 with FNC1 in first position (GS1-128); ]C0 would be plain Code 128
        Assert.Equal("]C1", result.ResultMetadata[ResultMetadataType.SYMBOLOGY_IDENTIFIER]);
    }

    [Fact]
    public void Matrix_HasNoMargin_AndRowEndsInTheStopPattern()
    {
        var matrix = new GS1128BarcodeGenerator().CreateSsccMatrix(new SSCCGenerator("0614141", 1).GenerateSSCC());

        Assert.Equal(1, matrix.Height);
        Assert.True(matrix[0, 0]);                    // start character begins with a bar
        Assert.True(matrix[matrix.Width - 1, 0]);     // stop pattern ends with a bar
        // start C + FNC1 + 10 digit pairs + check = 13 symbols of 11 modules, plus the 13-module stop pattern
        Assert.Equal(13 * 11 + 13, matrix.Width);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("00061414100000001X")]
    [InlineData("000614141000000010")] // wrong check digit
    public void Matrix_RejectsAnythingButAValidSscc(string? sscc) =>
        Assert.Throws<ArgumentException>(() => new GS1128BarcodeGenerator().CreateSsccMatrix(sscc!));

    /// <summary>Decodes the module row in memory (quiet zone, scaled up) with ZXing.Net's Code 128 reader</summary>
    private static Result? Decode(BitMatrix matrix)
    {
        const int scale = 3, quiet = 10, height = 20;
        var width = (matrix.Width + 2 * quiet) * scale;
        var luminance = new byte[width * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var mx = x / scale - quiet;
                luminance[y * width + x] = mx >= 0 && mx < matrix.Width && matrix[mx, 0] ? (byte)0 : (byte)255;
            }

        var source = new RGBLuminanceSource(luminance, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
        return new Code128Reader().decode(new BinaryBitmap(new GlobalHistogramBinarizer(source)));
    }
}
