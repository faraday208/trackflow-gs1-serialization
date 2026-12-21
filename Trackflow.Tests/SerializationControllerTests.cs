using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// Print and camera outcomes are random (not injectable): assertions are about status codes, body shape and the
/// invariants that hold for every outcome. Rejections that must be deterministic are not forced over HTTP.
/// </summary>
public class SerializationControllerTests
{
    private static async Task<Guid> NewWorkOrderAsync(HttpClient client, int quantity) =>
        (await CreateWorkOrderAsync(client, SeedProduct1Id, quantity)).Id;

    // --- print ---

    [Fact]
    public async Task PrintAll_Returns200_WithCountsThatAddUp_AndPersistsTheOutcome()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 5);

        var result = await (await client.PostAsync($"/api/serialization/{id}/print", null)).ExpectAsync<PrintBatchResult>(HttpStatusCode.OK);

        Assert.Equal(5, result.Total);
        Assert.Equal(5, result.Details.Count);
        Assert.Equal(5, result.Printed + result.Failed);
        var detail = await DetailAsync(client, id);
        Assert.Equal(result.Printed, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Printed));
        Assert.Equal(result.Failed, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Generated));
    }

    [Fact]
    public async Task PrintCount_PrintsOnlyTheRequestedNumber()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 5);

        var result = await (await client.PostAsync($"/api/serialization/{id}/print/2", null)).ExpectAsync<PrintBatchResult>(HttpStatusCode.OK);

        Assert.Equal(2, result.Total);
        var detail = await DetailAsync(client, id);
        Assert.Equal(3, detail.SerialNumbers.Skip(2).Count(s => s.Status == SerialNumberStatus.Generated));
    }

    [Fact]
    public async Task Print_UnknownWorkOrder_Is400_WithTheMessage()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var all = await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/print", null);
        var count = await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/print/3", null);

        Assert.Equal(HttpStatusCode.BadRequest, all.StatusCode);
        Assert.Equal("Work order not found", await all.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, count.StatusCode);
    }

    [Fact]
    public async Task Print_NonIntegerCount_IsNotRouted()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/print/abc", null)).StatusCode);
    }

    // --- verify ---

    [Fact]
    public async Task VerifyAll_Returns200_WithCountsThatAddUp()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 4);
        for (var i = 0; i < 40 && (await DetailAsync(client, id)).SerialNumbers.Any(s => s.Status == SerialNumberStatus.Generated); i++)
            await client.PostAsync($"/api/serialization/{id}/print", null);

        var result = await (await client.PostAsync($"/api/serialization/{id}/verify", null)).ExpectAsync<VerifyBatchResult>(HttpStatusCode.OK);

        Assert.Equal(4, result.Total);
        Assert.Equal(4, result.Verified + result.Rejected);
        var detail = await DetailAsync(client, id);
        Assert.Equal(result.Verified, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Verified));
        Assert.Equal(result.Rejected, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Rejected));
    }

    [Fact]
    public async Task VerifyAll_UnknownWorkOrder_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/verify", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Work order not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task VerifySingle_OfAGeneratedSerial_Is200_WithSuccessFalseAndTheReason()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 1);
        var serial = (await DetailAsync(client, id)).SerialNumbers.Single();

        var response = await client.PostAsync($"/api/serialization/{serial.Id}/verify-single", null);

        var result = await response.ExpectAsync<VerifyResult>(HttpStatusCode.OK);
        Assert.False(result.Success);
        Assert.Equal(serial.Id, result.SerialNumberId);
        Assert.Contains("current status: Generated", result.Message);
        Assert.Equal(serial.GS1Barcode, result.ExpectedBarcode);
    }

    [Fact]
    public async Task VerifySingle_UnknownSerial_Is200_WithNotFoundMessage()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var result = await (await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/verify-single", null))
            .ExpectAsync<VerifyResult>(HttpStatusCode.OK);

        Assert.False(result.Success);
        Assert.Equal("Serial number not found", result.Message);
    }

    [Fact]
    public async Task RetryVerify_OfARejectedSerial_VerifiesIt_AndOfAnyOtherSerialRefuses()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 1);
        var serial = (await DetailAsync(client, id)).SerialNumbers.Single();

        var refused = await (await client.PostAsync($"/api/serialization/{serial.Id}/retry-verify", null)).ExpectAsync<VerifyResult>(HttpStatusCode.OK);
        Assert.False(refused.Success);
        Assert.Contains("Only rejected serials can be retried", refused.Message);

        // Drive the single serial to a rejection: print until printed, then the camera either verifies it or rejects it
        for (var i = 0; i < 40 && (await DetailAsync(client, id)).SerialNumbers.Single().Status == SerialNumberStatus.Generated; i++)
            await client.PostAsync($"/api/serialization/{id}/print", null);
        await client.PostAsync($"/api/serialization/{serial.Id}/verify-single", null);

        var status = (await DetailAsync(client, id)).SerialNumbers.Single().Status;
        if (status == SerialNumberStatus.Rejected)
        {
            var retried = await (await client.PostAsync($"/api/serialization/{serial.Id}/retry-verify", null)).ExpectAsync<VerifyResult>(HttpStatusCode.OK);
            Assert.True(retried.Success);
            Assert.Equal("Manual verification successful", retried.Message);
        }
        else
        {
            Assert.Equal(SerialNumberStatus.Verified, status);
        }
        Assert.Equal(SerialNumberStatus.Verified, (await DetailAsync(client, id)).SerialNumbers.Single().Status);
    }

    [Fact]
    public async Task RetryVerify_UnknownSerial_Is200_WithNotFoundMessage()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var result = await (await client.PostAsync($"/api/serialization/{Guid.NewGuid()}/retry-verify", null))
            .ExpectAsync<VerifyResult>(HttpStatusCode.OK);

        Assert.False(result.Success);
        Assert.Equal("Serial number not found", result.Message);
    }

    // --- status ---

    [Fact]
    public async Task Status_ReportsCountsPerStatus()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 6);
        await client.PostAsync($"/api/serialization/{id}/print/3", null);

        var status = await (await client.GetAsync($"/api/serialization/{id}/status")).ExpectAsync<ProductionStatus>(HttpStatusCode.OK);

        Assert.Equal(id, status.WorkOrderId);
        Assert.Equal(6, status.TotalSerials);
        Assert.Equal(6, status.Generated + status.Printed);
        Assert.True(status.Printed <= 3);
        Assert.Equal(0, status.Verified + status.Rejected + status.Aggregated);
        Assert.False(status.IsRunning);
    }

    [Fact]
    public async Task Status_UnknownWorkOrder_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/serialization/{Guid.NewGuid()}/status");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Work order not found", await response.Content.ReadAsStringAsync());
    }

    // --- data matrix and label ---

    [Fact]
    public async Task DataMatrix_ReturnsSvg_WithTheRequestedModuleSize()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var serial = (await DetailAsync(client, await NewWorkOrderAsync(client, 1))).SerialNumbers.Single();

        var small = await client.GetAsync($"/api/serialization/{serial.Id}/datamatrix?moduleSize=2");
        var large = await client.GetAsync($"/api/serialization/{serial.Id}/datamatrix?moduleSize=10");

        Assert.Equal(HttpStatusCode.OK, small.StatusCode);
        Assert.Equal("image/svg+xml", small.Content.Headers.ContentType?.MediaType);
        var smallSvg = XDocument.Parse(await small.Content.ReadAsStringAsync()).Root!;
        var largeSvg = XDocument.Parse(await large.Content.ReadAsStringAsync()).Root!;
        Assert.Equal("svg", smallSvg.Name.LocalName);
        Assert.True(int.Parse(largeSvg.Attribute("width")!.Value) > int.Parse(smallSvg.Attribute("width")!.Value));
    }

    [Theory]
    [InlineData(-5, 1)]
    [InlineData(0, 1)]
    [InlineData(500, 20)]
    public async Task DataMatrix_ClampsTheModuleSize(int requested, int clampedTo)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var serial = (await DetailAsync(client, await NewWorkOrderAsync(client, 1))).SerialNumbers.Single();

        var asked = await client.GetStringAsync($"/api/serialization/{serial.Id}/datamatrix?moduleSize={requested}");
        var expected = await client.GetStringAsync($"/api/serialization/{serial.Id}/datamatrix?moduleSize={clampedTo}");

        Assert.Equal(expected, asked);
    }

    [Fact]
    public async Task DataMatrix_And_Label_UnknownSerial_Are404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/serialization/{id}/datamatrix")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/serialization/{id}/label.zpl")).StatusCode);
    }

    [Fact]
    public async Task ItemLabel_IsPlainTextZpl_WithTheSerialDataAndProductName()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var serial = (await DetailAsync(client, await NewWorkOrderAsync(client, 1))).SerialNumbers.Single();

        var response = await client.GetAsync($"/api/serialization/{serial.Id}/label.zpl");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var zpl = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("^XA", zpl.TrimStart());
        Assert.EndsWith("^XZ", zpl.TrimEnd());
        Assert.Contains("Demo Product 1", zpl);
        Assert.Contains("LOT2026A", zpl);
        Assert.Contains("(01) 08690000000012", zpl);
        Assert.Contains("0000000001", zpl);
    }

    [Fact]
    public async Task ASerialOfADeletedWorkOrder_HasNoSymbolAndNoLabel()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = await NewWorkOrderAsync(client, 1);
        var serial = (await DetailAsync(client, id)).SerialNumbers.Single();
        await client.DeleteAsync($"/api/workorders/{id}");

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/serialization/{serial.Id}/datamatrix")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/serialization/{serial.Id}/label.zpl")).StatusCode);
    }

    // --- whole flow ---

    [Fact]
    public async Task EndToEnd_CustomerProductWorkOrder_Print_Verify_Aggregate_DataMatrix_And_ZplLabels()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var customer = await CreateCustomerAsync(client, "Flow Pharma");
        var product = await CreateProductAsync(client, customer.Id, "Flow Tablets");
        var wo = await CreateWorkOrderAsync(client, product.Id, quantity: 5, boxCapacity: 2, palletCapacity: 2);

        // Start the line, print and verify everything (random rejects are recovered by the manual check)
        var started = await (await client.PostAsync($"/api/plc/{wo.Id}/start", null)).ExpectAsync<PLCStatus>(HttpStatusCode.OK);
        Assert.True(started.IsRunning);
        await VerifyAllAsync(client, wo.Id);
        var production = await client.GetFromJsonAsync<ProductionStatus>($"/api/serialization/{wo.Id}/status");
        Assert.Equal(5, production!.Verified);
        Assert.True(production.IsRunning);

        var aggregation = await (await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null)).ExpectAsync<AggregationResultDto>(HttpStatusCode.OK);
        Assert.Equal((5, 3, 2), (aggregation.TotalSerials, aggregation.TotalBoxes, aggregation.TotalPallets));
        await client.PostAsync($"/api/plc/{wo.Id}/stop", null);

        var detail = await DetailAsync(client, wo.Id);
        Assert.Equal(WorkOrderStatus.Completed, detail.Status); // aggregation completes the work order
        Assert.Equal(5, detail.AggregatedSerials);

        // DataMatrix of one serial
        var serial = detail.SerialNumbers.First();
        var svg = await client.GetAsync($"/api/serialization/{serial.Id}/datamatrix");
        Assert.Equal("svg", XDocument.Parse(await svg.Content.ReadAsStringAsync()).Root!.Name.LocalName);

        // Item label carries the barcode data of the serial
        var itemZpl = await client.GetStringAsync($"/api/serialization/{serial.Id}/label.zpl");
        Assert.Contains($"(01) {product.GTIN}", itemZpl);
        Assert.Contains("Flow Tablets", itemZpl);

        // Logistic labels of the pallet and of a box carry their SSCC and the company
        // Pallets hold 2 and 1 boxes, boxes 2, 2 and 1 items; the order of units is not defined, so pick the full ones
        var pallet = detail.PackingUnits.First(p => p.Children.Count == 2);
        var box = pallet.Children.First(b => b.ItemCount == 2);
        var palletZpl = await client.GetStringAsync($"/api/packing-units/{pallet.Id}/label.zpl");
        var boxZpl = await client.GetStringAsync($"/api/packing-units/{box.Id}/label.zpl");
        Assert.Contains($"^FD(00) {pallet.SSCC}^FS", palletZpl);
        Assert.Contains("Flow Pharma", palletZpl);
        Assert.Contains("^FDPallet - 2 boxes^FS", palletZpl);
        Assert.Contains($"^FD(00) {box.SSCC}^FS", boxZpl);
        Assert.Contains("^FDBox - 2 items^FS", boxZpl);
        Assert.NotEqual(pallet.SSCC, box.SSCC);

        // Completion signal for the pallet
        Assert.True(await (await client.PostAsync($"/api/plc/pallet/{pallet.Id}/complete", null)).ReadAsync<bool>());
    }
}
