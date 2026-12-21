using System.Net;
using System.Net.Http.Json;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class PlcAndPackingUnitsControllerTests
{
    // --- PLC ---

    [Fact]
    public async Task Start_Returns200_WithRunningStatus_AndTheWorkOrderMovesToInProgress()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var status = await (await client.PostAsync($"/api/plc/{wo.Id}/start", null)).ExpectAsync<PLCStatus>(HttpStatusCode.OK);

        Assert.Equal(wo.Id, status.WorkOrderId);
        Assert.True(status.IsRunning);
        Assert.NotNull(status.StartedAt);
        Assert.Null(status.StoppedAt);
        Assert.Equal("Production line started", status.Message);
        Assert.Equal(WorkOrderStatus.InProgress, (await client.GetFromJsonAsync<WorkOrderDto>($"/api/workorders/{wo.Id}"))!.Status);
    }

    [Fact]
    public async Task Start_UnknownWorkOrder_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/api/plc/{Guid.NewGuid()}/start", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Work order not found", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Stop_AfterStart_ReportsStopped_AndStatusFollows()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);
        await client.PostAsync($"/api/plc/{wo.Id}/start", null);

        var stopped = await (await client.PostAsync($"/api/plc/{wo.Id}/stop", null)).ExpectAsync<PLCStatus>(HttpStatusCode.OK);
        var status = await client.GetFromJsonAsync<PLCStatus>($"/api/plc/{wo.Id}/status");

        Assert.False(stopped.IsRunning);
        Assert.NotNull(stopped.StoppedAt);
        Assert.Equal("Production line stopped", stopped.Message);
        Assert.False(status!.IsRunning);
        Assert.Equal(stopped.StoppedAt, status.StoppedAt);
    }

    [Fact]
    public async Task Stop_WithoutStart_Is200_AlreadyStopped_AndUnknownWorkOrderIs400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var idle = await (await client.PostAsync($"/api/plc/{wo.Id}/stop", null)).ExpectAsync<PLCStatus>(HttpStatusCode.OK);
        var unknown = await client.PostAsync($"/api/plc/{Guid.NewGuid()}/stop", null);

        Assert.Equal("Production is already stopped", idle.Message);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal("Work order not found", await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Status_BeforeStart_IsNotRunning_AndIsAnswered200EvenForUnknownIds()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var unknownId = Guid.NewGuid();

        var status = await (await client.GetAsync($"/api/plc/{unknownId}/status")).ExpectAsync<PLCStatus>(HttpStatusCode.OK);

        Assert.Equal(unknownId, status.WorkOrderId);
        Assert.False(status.IsRunning);
        Assert.Equal("Production has not been started", status.Message);
    }

    [Fact]
    public async Task PalletComplete_ForUnknownId_Is200_False_AndForBoxFalse_ForPalletTrue()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2, boxCapacity: 1, palletCapacity: 2);
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        var pallet = (await DetailAsync(client, wo.Id)).PackingUnits.Single();
        var box = pallet.Children.First();

        var unknown = await (await client.PostAsync($"/api/plc/pallet/{Guid.NewGuid()}/complete", null)).ExpectAsync<bool>(HttpStatusCode.OK);
        var boxResult = await (await client.PostAsync($"/api/plc/pallet/{box.Id}/complete", null)).ExpectAsync<bool>(HttpStatusCode.OK);
        var palletResult = await (await client.PostAsync($"/api/plc/pallet/{pallet.Id}/complete", null)).ExpectAsync<bool>(HttpStatusCode.OK);

        Assert.False(unknown);
        Assert.False(boxResult);
        Assert.True(palletResult);
    }

    // --- packing unit labels ---

    [Fact]
    public async Task Label_UnknownPackingUnit_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/packing-units/{Guid.NewGuid()}/label.zpl")).StatusCode);
    }

    [Fact]
    public async Task Label_OfABox_IsPlainTextZpl_WithSsccBarcodeAndContents()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var customer = await CreateCustomerAsync(client, "Label Co");
        var product = await CreateProductAsync(client, customer.Id, "Label Product");
        var wo = await CreateWorkOrderAsync(client, product.Id, quantity: 3, boxCapacity: 3, palletCapacity: 1, lot: "LBL1");
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        var box = (await DetailAsync(client, wo.Id)).PackingUnits.Single().Children.Single();

        var response = await client.GetAsync($"/api/packing-units/{box.Id}/label.zpl");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var zpl = await response.Content.ReadAsStringAsync();
        Assert.Contains($">;>800{box.SSCC}", zpl);
        Assert.Contains("^FDLabel Co^FS", zpl);
        Assert.Contains("^FDLabel Product^FS", zpl);
        Assert.Contains("^FDLot: LBL1^FS", zpl);
        Assert.Contains("^FDExpiry: 2028-06-30^FS", zpl);
        Assert.Contains("^FDBox - 3 items^FS", zpl);
    }

    [Fact]
    public async Task Label_AfterReset_PackingUnitIsGone()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2, boxCapacity: 2, palletCapacity: 1);
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        var pallet = (await DetailAsync(client, wo.Id)).PackingUnits.Single();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/packing-units/{pallet.Id}/label.zpl")).StatusCode);

        await client.PostAsync($"/api/workorders/{wo.Id}/reset", null);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/packing-units/{pallet.Id}/label.zpl")).StatusCode);
    }
}
