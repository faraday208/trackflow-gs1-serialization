using System.Net;
using System.Net.Http.Json;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

public class WorkOrdersControllerTests
{
    [Fact]
    public async Task List_ReturnsTheSeededWorkOrder_WithProductData()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var list = await (await client.GetAsync("/api/workorders")).ExpectAsync<List<WorkOrderDto>>(HttpStatusCode.OK);

        var seeded = Assert.Single(list);
        Assert.Equal(SeedWorkOrderId, seeded.Id);
        Assert.Equal(SeedProduct1Id, seeded.ProductId);
        Assert.Equal("Demo Product 1", seeded.ProductName);
        Assert.Equal("08690000000012", seeded.GTIN);
        Assert.Equal(100, seeded.Quantity);
        Assert.Equal("LOT001", seeded.LotNumber);
        Assert.Equal(WorkOrderStatus.Created, seeded.Status);
    }

    [Fact]
    public async Task Create_Returns201_WithLocationAndBody()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = 12, LotNumber = "L-1", ExpiryDate = new DateTime(2028, 1, 31),
            SerialStart = 5000, BoxCapacity = 4, PalletCapacity = 3
        });

        var created = await response.ExpectAsync<WorkOrderDto>(HttpStatusCode.Created);
        Assert.Equal(12, created.Quantity);
        Assert.Equal("L-1", created.LotNumber);
        Assert.Equal(4, created.BoxCapacity);
        Assert.Equal(3, created.PalletCapacity);
        Assert.Equal(WorkOrderStatus.Created, created.Status);
        Assert.Equal("Demo Product 1", created.ProductName);
        Assert.EndsWith($"/api/WorkOrders/{created.Id}", response.Headers.Location!.AbsolutePath, StringComparison.OrdinalIgnoreCase);

        var detail = await DetailAsync(client, created.Id);
        Assert.Equal(12, detail.TotalSerials);
        Assert.Equal("0000005000", detail.SerialNumbers.First().Serial);
        Assert.Equal("0000005011", detail.SerialNumbers.Last().Serial);
    }

    [Fact]
    public async Task Create_WithoutOptionalFields_UsesTheDtoDefaults()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync("/api/workorders", RawJson(
            $"{{\"productId\":\"{SeedProduct1Id}\",\"quantity\":3,\"lotNumber\":\"L\",\"expiryDate\":\"2028-01-31T00:00:00\"}}"));

        var created = await response.ExpectAsync<WorkOrderDto>(HttpStatusCode.Created);
        Assert.Equal(10, created.BoxCapacity);
        Assert.Equal(10, created.PalletCapacity);
        Assert.Equal("0000000001", (await DetailAsync(client, created.Id)).SerialNumbers.First().Serial);
    }

    [Theory]
    [InlineData(0, "LOT", "Quantity")]
    [InlineData(10_001, "LOT", "Quantity")]
    [InlineData(5, "", "Lot number")]
    [InlineData(5, "123456789012345678901", "Lot number")]
    public async Task Create_WithInvalidInput_Is400_WithTheReason(int quantity, string lot, string messagePart)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = SeedProduct1Id, Quantity = quantity, LotNumber = lot, ExpiryDate = new DateTime(2028, 1, 1)
        });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Contains(messagePart, await response.Content.ReadAsStringAsync());
        Assert.Single(await client.GetFromJsonAsync<List<WorkOrderDto>>("/api/workorders") ?? []);
    }

    [Fact]
    public async Task Create_WithUnknownProduct_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = Guid.NewGuid(), Quantity = 1, LotNumber = "L", ExpiryDate = new DateTime(2028, 1, 1)
        });

        Assert.Equal("Product not found", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Create_WithOverlappingSerialRange_Is409()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var product = await CreateProductAsync(client, SeedCustomerId);
        await CreateWorkOrderAsync(client, product.Id, quantity: 10, serialStart: 1);

        var response = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
        {
            ProductId = product.Id, Quantity = 5, LotNumber = "L2", ExpiryDate = new DateTime(2028, 1, 1), SerialStart = 8
        });

        Assert.Contains("already used or reserved", await ProblemDetailAsync(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task GetById_And_Detail_Unknown_Are404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{id}/detail")).StatusCode);
    }

    [Fact]
    public async Task GetById_ReturnsTheWorkOrder()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var dto = await (await client.GetAsync($"/api/workorders/{SeedWorkOrderId}")).ExpectAsync<WorkOrderDto>(HttpStatusCode.OK);

        Assert.Equal(SeedWorkOrderId, dto.Id);
        Assert.Equal("LOT001", dto.LotNumber);
    }

    [Fact]
    public async Task Detail_ShowsProductCustomerSerialsAndTotals()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 3);

        var detail = await (await client.GetAsync($"/api/workorders/{wo.Id}/detail")).ExpectAsync<WorkOrderDetailDto>(HttpStatusCode.OK);

        Assert.Equal(wo.Id, detail.Id);
        Assert.Equal("Demo Product 1", detail.Product.Name);
        Assert.Equal("Demo Company Ltd.", detail.Customer.CompanyName);
        Assert.Equal(3, detail.TotalSerials);
        Assert.Equal(3, detail.SerialNumbers.Count);
        Assert.All(detail.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
        Assert.StartsWith("(01)08690000000012(21)", detail.SerialNumbers[0].GS1Barcode);
        Assert.Equal(0, detail.TotalBoxes + detail.TotalPallets + detail.AggregatedSerials);
        Assert.Empty(detail.PackingUnits);
    }

    [Fact]
    public async Task UpdateStatus_Returns204_AndIsVisibleInTheWorkOrder()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var response = await client.PutAsJsonAsync($"/api/workorders/{wo.Id}/status", WorkOrderStatus.Completed);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(WorkOrderStatus.Completed, (await client.GetFromJsonAsync<WorkOrderDto>($"/api/workorders/{wo.Id}"))!.Status);
    }

    [Fact]
    public async Task UpdateStatus_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PutAsJsonAsync($"/api/workorders/{Guid.NewGuid()}/status", WorkOrderStatus.Cancelled);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Aggregate_WithNothingVerified_Is409()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);

        var response = await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);

        Assert.Contains("No verified serial numbers", await ProblemDetailAsync(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Aggregate_UnknownWorkOrder_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/api/workorders/{Guid.NewGuid()}/aggregate", null);

        Assert.Equal("Work order not found", await ProblemDetailAsync(response, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Aggregate_VerifiedSerials_BuildsBoxesAndPallets_WithValidSsccs()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 5, boxCapacity: 2, palletCapacity: 2);
        await VerifyAllAsync(client, wo.Id);

        var result = await (await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null)).ExpectAsync<AggregationResultDto>(HttpStatusCode.OK);

        Assert.Equal(wo.Id, result.WorkOrderId);
        Assert.Equal(5, result.TotalSerials);
        Assert.Equal(3, result.TotalBoxes);
        Assert.Equal(2, result.TotalPallets);
        Assert.Equal(2, result.BoxCapacity);
        Assert.Equal(2, result.PalletCapacity);

        var detail = await DetailAsync(client, wo.Id);
        Assert.Equal(5, detail.AggregatedSerials);
        Assert.All(detail.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Aggregated, s.Status));
        Assert.Equal(2, detail.PackingUnits.Count); // top level: the pallets
        Assert.All(detail.PackingUnits, p =>
        {
            Assert.Equal(PackingUnitType.Pallet, p.Type);
            Assert.Equal(18, p.SSCC.Length);
        });
        Assert.Equal(new[] { 1, 2 }, detail.PackingUnits.Select(p => p.ItemCount).Order()); // boxes per pallet (order of units is not defined)
        Assert.Equal(new[] { 1, 2, 2 }, detail.PackingUnits.SelectMany(p => p.Children).Select(b => b.ItemCount).Order()); // items per box
        var ssccs = detail.PackingUnits.Concat(detail.PackingUnits.SelectMany(p => p.Children)).Select(p => p.SSCC).ToList();
        Assert.Equal(ssccs.Count, ssccs.Distinct().Count());
    }

    [Fact]
    public async Task CreateBox_FromVerifiedSerials_Returns201_WithAnSscc_AndMarksThemAggregated()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 3);
        await VerifyAllAsync(client, wo.Id);
        var ids = (await DetailAsync(client, wo.Id)).SerialNumbers.Take(2).Select(s => s.Id).ToList();

        var box = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", ids)).ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);

        Assert.Equal(PackingUnitType.Box, box.Type);
        Assert.Equal(2, box.ItemCount);
        Assert.Equal(18, box.SSCC.Length);
        var detail = await DetailAsync(client, wo.Id);
        Assert.Equal(2, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Aggregated && s.PackingUnitId == box.Id));
        Assert.Equal(SerialNumberStatus.Verified, detail.SerialNumbers.Last().Status);
    }

    [Fact]
    public async Task CreateBox_NotVerifiedSerialIs409_UnknownSerialIs400_AndChangesNothing()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);
        var generated = (await DetailAsync(client, wo.Id)).SerialNumbers.First().Id; // still Generated

        var notVerified = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { generated });
        var unknown = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", new[] { Guid.NewGuid() });

        Assert.Contains("not eligible", await ProblemDetailAsync(notVerified, HttpStatusCode.Conflict));
        await AssertProblemAsync(unknown, HttpStatusCode.BadRequest);
        Assert.Equal(0, (await DetailAsync(client, wo.Id)).TotalBoxes);
    }

    [Fact]
    public async Task CreateBox_UnknownWorkOrder_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync($"/api/workorders/{Guid.NewGuid()}/boxes", new[] { Guid.NewGuid() });

        Assert.Equal("Work order not found", await ProblemDetailAsync(response, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task CreatePallet_FromBoxes_Returns201_AndLinksTheBoxes()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 4);
        await VerifyAllAsync(client, wo.Id);
        var serials = (await DetailAsync(client, wo.Id)).SerialNumbers;
        var box1 = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", serials.Take(2).Select(s => s.Id))).ReadAsync<PackingUnitDto>();
        var box2 = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", serials.Skip(2).Select(s => s.Id))).ReadAsync<PackingUnitDto>();

        var pallet = await (await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { box1.Id, box2.Id }))
            .ExpectAsync<PackingUnitDto>(HttpStatusCode.Created);

        Assert.Equal(PackingUnitType.Pallet, pallet.Type);
        Assert.Equal(2, pallet.ItemCount);
        var detail = await DetailAsync(client, wo.Id);
        var top = Assert.Single(detail.PackingUnits);
        Assert.Equal(pallet.Id, top.Id);
        Assert.Equal(new[] { box1.Id, box2.Id }.OrderBy(i => i), top.Children.Select(c => c.Id).OrderBy(i => i));
    }

    [Fact]
    public async Task CreatePallet_UnknownBoxIs400_UnknownWorkOrderIs404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var badBox = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", new[] { Guid.NewGuid() });
        var badOrder = await client.PostAsJsonAsync($"/api/workorders/{Guid.NewGuid()}/pallets", new[] { Guid.NewGuid() });

        Assert.Equal("Some boxes do not exist in this work order", await ProblemDetailAsync(badBox, HttpStatusCode.BadRequest));
        Assert.Equal("Work order not found", await ProblemDetailAsync(badOrder, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Reset_Returns204_RestoresSerialsToGenerated_AndRemovesThePackingUnits()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 4);
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);

        var response = await client.PostAsync($"/api/workorders/{wo.Id}/reset", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var detail = await DetailAsync(client, wo.Id);
        Assert.All(detail.SerialNumbers, s =>
        {
            Assert.Equal(SerialNumberStatus.Generated, s.Status);
            Assert.Null(s.PackingUnitId);
        });
        Assert.Empty(detail.PackingUnits);
        Assert.Equal(WorkOrderStatus.Created, detail.Status);
    }

    [Fact]
    public async Task Reset_Unknown_Is404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/workorders/{Guid.NewGuid()}/reset", null)).StatusCode);
    }

    [Fact]
    public async Task Delete_Returns204_HidesTheWorkOrder_AndASecondDeleteIs404()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 2);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/workorders/{wo.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{wo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/workorders/{wo.Id}/detail")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/workorders/{wo.Id}")).StatusCode);
        Assert.DoesNotContain(await client.GetFromJsonAsync<List<WorkOrderDto>>("/api/workorders") ?? [], w => w.Id == wo.Id);
    }

    [Fact]
    public async Task UpdateStatus_UndefinedValue_Is400_AndStoresNothing()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var response = await client.PutAsJsonAsync($"/api/workorders/{wo.Id}/status", 99);

        Assert.Contains("Invalid work order status", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
        Assert.Equal(WorkOrderStatus.Created, (await client.GetFromJsonAsync<WorkOrderDto>($"/api/workorders/{wo.Id}"))!.Status);
    }

    [Fact]
    public async Task CreateBoxAndPallet_WithEmptyList_Are400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, quantity: 1);

        var box = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/boxes", Array.Empty<Guid>());
        var pallet = await client.PostAsJsonAsync($"/api/workorders/{wo.Id}/pallets", Array.Empty<Guid>());

        Assert.Contains("at least one", await ProblemDetailAsync(box, HttpStatusCode.BadRequest));
        Assert.Contains("at least one", await ProblemDetailAsync(pallet, HttpStatusCode.BadRequest));
        Assert.Equal(0, (await DetailAsync(client, wo.Id)).TotalBoxes + (await DetailAsync(client, wo.Id)).TotalPallets);
    }
}
