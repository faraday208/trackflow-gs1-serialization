using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Trackflow.API.Demo;
using Trackflow.Application.GS1;
using Trackflow.Domain.Entities;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// The demo seed writes thousands of rows directly instead of going through the services, so these tests hold it to the
/// same rules: the integrity checks of scripts/race-check.sh (duplicate SSCC, duplicate live GTIN and GLN, packing unit
/// without a valid SSCC, barcode GTIN differing from the product, rows under deleted parents) as queries over the seeded
/// database, the rules the services enforce (serial unique per GTIN, capacities, status consistency, SSCC counters), and
/// finally the real services and HTTP API working on top of the seed.
/// </summary>
public sealed class DemoSeedDataTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);

    private readonly TestDb _db = new();

    public async Task InitializeAsync() =>
        await new DemoSeeder(null, new FakeTimeProvider(Now)).SeedIfEmptyAsync(_db.Context);

    public Task DisposeAsync()
    {
        _db.Dispose();
        return Task.CompletedTask;
    }

    // The queries are constants of this class, never input
#pragma warning disable EF1002
    private Task<int> CountAsync(string sql) => _db.Context.Database.SqlQueryRaw<int>($"SELECT COUNT(*) AS Value FROM ({sql})").SingleAsync();
#pragma warning restore EF1002

    // ---- the integrity checks of scripts/race-check.sh, over the whole seeded database ----

    [Fact]
    public async Task RaceCheckIntegrityQueries_AllReturnZero()
    {
        var checks = new Dictionary<string, string>
        {
            ["duplicate SSCC"] = "SELECT SSCC FROM PackingUnits GROUP BY SSCC HAVING COUNT(*) > 1",
            ["duplicate live GTIN"] = "SELECT GTIN FROM Products WHERE IsDeleted = 0 GROUP BY GTIN HAVING COUNT(*) > 1",
            ["duplicate live GLN"] = "SELECT GLN FROM Customers WHERE IsDeleted = 0 GROUP BY GLN HAVING COUNT(*) > 1",
            ["packing unit without valid 18-digit SSCC"] = "SELECT Id FROM PackingUnits WHERE length(SSCC) <> 18 OR SSCC GLOB '*[^0-9]*'",
            ["serial barcode GTIN differs from product"] =
                "SELECT s.Id FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId JOIN Products p ON p.Id = w.ProductId WHERE substr(s.GS1Barcode, 5, 14) <> p.GTIN",
            ["product under deleted customer"] =
                "SELECT p.Id FROM Products p JOIN Customers c ON c.Id = p.CustomerId WHERE p.IsDeleted = 0 AND c.IsDeleted = 1",
            ["work order under deleted product"] =
                "SELECT w.Id FROM WorkOrders w JOIN Products p ON p.Id = w.ProductId WHERE w.IsDeleted = 0 AND p.IsDeleted = 1",
            ["packing unit under deleted work order"] =
                "SELECT u.Id FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId WHERE u.IsDeleted = 0 AND w.IsDeleted = 1",
            ["serial number under deleted work order"] =
                "SELECT s.Id FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId WHERE s.IsDeleted = 0 AND w.IsDeleted = 1",
            // The rule WorkOrderService enforces in code: a serial number is unique per GTIN, across work orders
            ["duplicate serial per GTIN"] =
                "SELECT p.GTIN, s.Serial FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId JOIN Products p ON p.Id = w.ProductId GROUP BY p.GTIN, s.Serial HAVING COUNT(*) > 1",
            ["live row soft-deleted flag set without a date"] =
                "SELECT Id FROM SerialNumbers WHERE IsDeleted = 1 OR DeletedAt IS NOT NULL",
        };

        foreach (var (name, sql) in checks)
            Assert.True(0 == await CountAsync(sql), $"{name}: the query found rows");
    }

    [Fact]
    public async Task Counts_AreWhatTheDemoPromises()
    {
        var customers = await _db.Context.Customers.ToListAsync();
        Assert.Equal(3, customers.Count);
        Assert.Equal(14, await _db.Context.Products.CountAsync());

        var orders = await _db.Context.WorkOrders.ToListAsync();
        Assert.InRange(orders.Count, 36, 45);
        var serials = await _db.Context.SerialNumbers.CountAsync();
        Assert.InRange(serials, 5_000, 8_000);
        Assert.Equal(serials, orders.Sum(o => o.Quantity));

        // A mix of states
        Assert.True(orders.Count(o => o.Status == WorkOrderStatus.Completed) > orders.Count / 2);
        Assert.InRange(orders.Count(o => o.Status == WorkOrderStatus.InProgress), 4, 10);
        Assert.InRange(orders.Count(o => o.Status == WorkOrderStatus.Created), 2, 5);
        Assert.Equal(1, orders.Count(o => o.Status == WorkOrderStatus.Cancelled));
        Assert.InRange(orders.Min(o => o.Quantity), 20, 25);
        Assert.InRange(orders.Max(o => o.Quantity), 400, 600);

        var rejected = await _db.Context.SerialNumbers.CountAsync(s => s.Status == SerialNumberStatus.Rejected);
        Assert.InRange(rejected, 5, 15);
        // some rejected units were checked again by hand: verified or aggregated, with a later inspection time than their batch
        Assert.True(await CountAsync("SELECT 1 FROM SerialNumbers s WHERE s.Status IN (2, 4) AND s.InspectedAt > (SELECT MIN(x.InspectedAt) FROM SerialNumbers x WHERE x.WorkOrderId = s.WorkOrderId)") > 0);

        // each manufacturer has products and work orders
        foreach (var customer in customers)
            Assert.True(await _db.Context.WorkOrders.CountAsync(w => w.Product.CustomerId == customer.Id) >= 10);
    }

    [Fact]
    public async Task OrdersAreSpreadOverFiveWeeks_WithExpiryAndLotsInOrder()
    {
        var now = Now.UtcDateTime;
        var orders = await _db.Context.WorkOrders.OrderBy(o => o.CreatedAt).ToListAsync();

        Assert.True(orders[0].CreatedAt < now.AddDays(-32) && orders[0].CreatedAt > now.AddDays(-36));
        Assert.All(orders, o => Assert.True(o.CreatedAt < now));
        Assert.All(orders, o => Assert.InRange(o.ExpiryDate, now.AddMonths(17), now.AddMonths(37)));
        Assert.All(orders, o => Assert.Matches("^[A-Za-z0-9-]{1,20}$", o.LotNumber));
        Assert.Equal(orders.Count, orders.Select(o => o.LotNumber).Distinct().Count());

        // Nothing is dated after the reset, and a step never comes before the step it follows
        var maxStamp = await _db.Context.SerialNumbers.MaxAsync(s => s.UpdatedAt);
        Assert.True(maxStamp < now);
        Assert.True(await _db.Context.PackingUnits.MaxAsync(u => u.CreatedAt) < now);
        Assert.Equal(0, await CountAsync("SELECT s.Id FROM SerialNumbers s JOIN WorkOrders w ON w.Id = s.WorkOrderId WHERE s.PrintedAt < w.CreatedAt OR s.InspectedAt < s.PrintedAt"));
        Assert.Equal(0, await CountAsync("SELECT u.Id FROM PackingUnits u JOIN WorkOrders w ON w.Id = u.WorkOrderId WHERE u.CreatedAt < w.CreatedAt"));
    }

    // ---- the rules the services enforce ----

    [Fact]
    public async Task EverySscc_IsValid_AndEveryCounterStandsJustAboveItsPrefix()
    {
        var units = await _db.Context.PackingUnits.ToListAsync();
        Assert.InRange(units.Count, 150, 600);
        Assert.All(units, u => Assert.True(SSCCGenerator.ValidateSSCC(u.SSCC), u.SSCC));

        var glnPrefixes = DemoSeeder.Glns.Select(g => g[..7]).ToList();
        var counters = await _db.Context.SsccCounters.ToDictionaryAsync(c => c.CompanyPrefix, c => c.NextReference);
        Assert.Equal(glnPrefixes.Order(), counters.Keys.Order());
        foreach (var prefix in glnPrefixes)
        {
            var references = units.Where(u => u.SSCC.StartsWith("0" + prefix)).Select(u => long.Parse(u.SSCC.Substring(8, 9))).OrderBy(r => r).ToList();
            Assert.NotEmpty(references);
            Assert.Equal(references.Max() + 1, counters[prefix]);                // the next reference is free
            Assert.Equal(references.Count, references.Distinct().Count());
            Assert.Equal(references.Count, references.Max() - references.Min() + 1); // one unbroken run, no gaps
        }
        Assert.Equal(units.Count, units.Count(u => glnPrefixes.Any(p => u.SSCC.StartsWith("0" + p))));
    }

    [Fact]
    public async Task ParentsChildrenAndStatuses_AreConsistent()
    {
        var orders = await _db.Context.WorkOrders.AsNoTracking().ToListAsync();
        var serials = await _db.Context.SerialNumbers.AsNoTracking().ToListAsync();
        var units = await _db.Context.PackingUnits.AsNoTracking().ToListAsync();
        var serialsByOrder = serials.ToLookup(s => s.WorkOrderId);
        var unitsById = units.ToDictionary(u => u.Id);

        foreach (var order in orders)
        {
            var own = serialsByOrder[order.Id].ToList();
            Assert.Equal(order.Quantity, own.Count);
            Assert.Equal(order.Quantity, own.Select(s => s.Serial).Distinct().Count());
            var ownUnits = units.Where(u => u.WorkOrderId == order.Id).ToList();
            var boxes = ownUnits.Where(u => u.Type == PackingUnitType.Box).ToList();
            var pallets = ownUnits.Where(u => u.Type == PackingUnitType.Pallet).ToList();

            // Serial numbers run without a gap from the work order's start
            Assert.Equal(Enumerable.Range(order.SerialStart, order.Quantity).Select(n => n.ToString().PadLeft(10, '0')), own.Select(s => s.Serial).Order());

            // Aggregated if and only if in a box of this work order; only verified units are ever put in a box
            Assert.All(own, s => Assert.Equal(s.Status == SerialNumberStatus.Aggregated, s.PackingUnitId != null));
            Assert.All(own.Where(s => s.PackingUnitId != null), s =>
            {
                var box = unitsById[s.PackingUnitId!.Value];
                Assert.Equal(PackingUnitType.Box, box.Type);
                Assert.Equal(order.Id, box.WorkOrderId);
                Assert.NotNull(s.PrintedAt);
                Assert.NotNull(s.InspectedAt);
            });
            // Capacities
            Assert.All(boxes, b => Assert.InRange(own.Count(s => s.PackingUnitId == b.Id), 1, order.BoxCapacity));
            Assert.All(pallets, p => Assert.InRange(boxes.Count(b => b.ParentId == p.Id), 1, order.PalletCapacity));
            Assert.All(boxes.Where(b => b.ParentId != null), b =>
            {
                Assert.Equal(PackingUnitType.Pallet, unitsById[b.ParentId!.Value].Type);
                Assert.Equal(order.Id, unitsById[b.ParentId.Value].WorkOrderId);
            });
            Assert.All(pallets, p => Assert.Null(p.ParentId));

            // Step timestamps follow the status
            Assert.All(own.Where(s => s.Status == SerialNumberStatus.Generated), s => { Assert.Null(s.PrintedAt); Assert.Null(s.InspectedAt); });
            Assert.All(own.Where(s => s.Status == SerialNumberStatus.Printed), s => { Assert.NotNull(s.PrintedAt); Assert.Null(s.InspectedAt); });
            Assert.All(own.Where(s => s.Status is SerialNumberStatus.Verified or SerialNumberStatus.Rejected or SerialNumberStatus.Aggregated),
                s => { Assert.NotNull(s.PrintedAt); Assert.NotNull(s.InspectedAt); });

            switch (order.Status)
            {
                case WorkOrderStatus.Created:
                case WorkOrderStatus.Cancelled:
                    Assert.All(own, s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
                    Assert.Empty(ownUnits);
                    break;
                case WorkOrderStatus.Completed:
                    // Everything that passed the camera is packed; units left rejected are not
                    Assert.DoesNotContain(own, s => s.Status is SerialNumberStatus.Generated or SerialNumberStatus.Printed or SerialNumberStatus.Verified);
                    Assert.Equal(own.Count(s => s.Status == SerialNumberStatus.Aggregated), own.Count(s => s.PackingUnitId != null));
                    Assert.Equal((int)Math.Ceiling((double)own.Count(s => s.Status == SerialNumberStatus.Aggregated) / order.BoxCapacity), boxes.Count);
                    Assert.Equal((int)Math.Ceiling((double)boxes.Count / order.PalletCapacity), pallets.Count);
                    Assert.All(boxes, b => Assert.NotNull(b.ParentId));
                    break;
                case WorkOrderStatus.InProgress:
                    Assert.Contains(own, s => s.Status != SerialNumberStatus.Generated); // it has started
                    Assert.Contains(own, s => s.Status != SerialNumberStatus.Aggregated); // and is not finished
                    break;
            }
        }

        // The states the demo is meant to show are all there
        Assert.Contains(orders, o => o.Status == WorkOrderStatus.InProgress && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Printed)
            && !serialsByOrder[o.Id].Any(s => s.Status is SerialNumberStatus.Verified or SerialNumberStatus.Aggregated));        // printed, not verified
        Assert.Contains(orders, o => o.Status == WorkOrderStatus.InProgress && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Verified)
            && !serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Aggregated));                                         // verified, not packed
        Assert.Contains(orders, o => o.Status == WorkOrderStatus.InProgress && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Aggregated)
            && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Verified)
            && units.Any(u => u.WorkOrderId == o.Id && u.Type == PackingUnitType.Box && u.ParentId == null));                       // partly packed with loose boxes and units
        Assert.Contains(orders, o => o.Status == WorkOrderStatus.Completed && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Rejected));
        Assert.Contains(orders, o => o.Status == WorkOrderStatus.InProgress && serialsByOrder[o.Id].Any(s => s.Status == SerialNumberStatus.Rejected));
    }

    [Fact]
    public async Task TheSameSerialNumber_ExistsUnderTwoGtins_AndTraceFindsBoth()
    {
        // Serial numbers are unique per GTIN, not globally: the featured product and one more start at 1
        var groups = await _db.Context.SerialNumbers.Where(s => s.Serial == "0000000001")
            .Select(s => s.WorkOrder.Product.GTIN).Distinct().ToListAsync();
        Assert.Equal(2, groups.Count);

        var trace = await new Trackflow.Application.Services.TraceService(_db.Context, new GS1Parser()).TraceAsync("0000000001");
        Assert.Equal(2, trace.Matches.Count);
    }

    [Fact]
    public async Task Seed_IsDeterministic_OnlyTimestampsMove()
    {
        using var other = new TestDb();
        await new DemoSeeder(null, new FakeTimeProvider(Now.AddDays(3).AddHours(6))).SeedIfEmptyAsync(other.Context);

        static async Task<List<string>> ShapeAsync(TestDb db)
        {
            var rows = new List<string>();
            foreach (var w in await db.Context.WorkOrders.Include(w => w.Product).OrderBy(w => w.LotNumber).ToListAsync())
            {
                var serials = await db.Context.SerialNumbers.Where(s => s.WorkOrderId == w.Id).ToListAsync();
                var units = await db.Context.PackingUnits.Where(u => u.WorkOrderId == w.Id).ToListAsync();
                rows.Add(string.Join("|", w.LotNumber, w.Product.GTIN, w.Quantity, w.SerialStart, w.Status, w.BoxCapacity, w.PalletCapacity,
                    string.Join(",", serials.GroupBy(s => s.Status).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}")),
                    string.Join(",", units.Select(u => u.SSCC).Order())));
            }
            return rows;
        }

        Assert.Equal(await ShapeAsync(_db), await ShapeAsync(other));
    }

    // ---- the real services, on top of the seed ----

    [Fact]
    public async Task ANewWorkOrderIsAggregatedOnTopOfTheSeed_WithoutConflict_ForEveryManufacturer()
    {
        var seededSscc = (await _db.Context.PackingUnits.Select(u => u.SSCC).ToListAsync()).ToHashSet();

        foreach (var customer in await _db.Context.Customers.ToListAsync())
        {
            var product = await _db.Context.Products.Where(p => p.CustomerId == customer.Id).OrderBy(p => p.Name).FirstAsync();
            var lastSerial = await _db.Context.SerialNumbers.Where(s => s.WorkOrder.ProductId == product.Id).MaxAsync(s => s.Serial);
            var order = await _db.CreateWorkOrderAsync(30, serialStart: int.Parse(lastSerial) + 1, boxCapacity: 10, palletCapacity: 2,
                lot: "NEW-" + customer.GLN[..4], productId: product.Id);
            await _db.VerifyAsync(order.Id);

            var result = await _db.Aggregation.AggregateWorkOrderAsync(order.Id);

            Assert.Equal(3, result.TotalBoxes);
            Assert.Equal(2, result.TotalPallets);
            var fresh = await _db.Context.PackingUnits.Where(u => u.WorkOrderId == order.Id).Select(u => u.SSCC).ToListAsync();
            Assert.Equal(5, fresh.Count);
            Assert.All(fresh, sscc =>
            {
                Assert.False(seededSscc.Contains(sscc), $"{sscc} was already issued by the seed");
                Assert.True(SSCCGenerator.ValidateSSCC(sscc));
                Assert.StartsWith("0" + customer.GLN[..7], sscc);
            });
        }
    }

    [Fact]
    public async Task ASerialRangeOfTheSeed_CannotBeReissued()
    {
        var featured = await _db.Context.Products.SingleAsync(p => p.GTIN == DemoSeeder.Gtin);

        var e = await Assert.ThrowsAsync<Trackflow.Application.Exceptions.ConflictException>(() =>
            _db.CreateWorkOrderAsync(5, serialStart: 10, productId: featured.Id));

        Assert.Contains("overlaps", e.Message);
    }
}

/// <summary>The seeded demo over HTTP: the whole line on top of the seed, and the stats the panel's overview reads.</summary>
public class DemoSeedApiTests : IClassFixture<DemoSeedApiTests.DemoFactory>
{
    public sealed class DemoFactory : IDisposable
    {
        public ConfiguredApiFactory Factory { get; } = new(new() { ["Demo:Enabled"] = "true", ["RateLimit:Enabled"] = "false" });
        public DemoFactory() => Factory.CreateClient(); // starts the host: schema and seed
        public void Dispose() => Factory.Dispose();
    }

    private readonly ConfiguredApiFactory _factory;

    public DemoSeedApiTests(DemoFactory fixture)
    {
        _factory = fixture.Factory;
    }

    [Fact]
    public async Task AWorkOrderCreatedPrintedVerifiedAndAggregatedThroughTheApi_NeverCollidesWithTheSeed()
    {
        var client = _factory.CreateApiClient();
        var products = (await client.GetJsonAsync<List<ProductDto>>("/api/products"))!;
        Assert.Equal(14, products.Count);
        var orders = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!;
        var seededSscc = new HashSet<string>();
        foreach (var o in orders.Where(o => o.Status == WorkOrderStatus.Completed))
            foreach (var p in (await ApiTestHelpers.DetailAsync(client, o.Id)).PackingUnits.SelectMany(p => new[] { p }.Concat(p.Children)))
                seededSscc.Add(p.SSCC);

        // One new work order for a product of each manufacturer, on the first free serial range of the product
        foreach (var product in products.GroupBy(p => p.CustomerId).Select(g => g.First()))
        {
            var free = 900_000 + products.IndexOf(product); // far above every seeded range
            var created = await client.PostAsJsonAsync("/api/workorders", new CreateWorkOrderDto
            {
                ProductId = product.Id, Quantity = 6, LotNumber = "API-NEW", ExpiryDate = new DateOnly(2029, 6, 30),
                SerialStart = free, BoxCapacity = 3, PalletCapacity = 2
            });
            var order = await created.ExpectAsync<WorkOrderDto>(HttpStatusCode.Created);
            await ApiTestHelpers.VerifyAllAsync(client, order.Id);

            var aggregated = await client.PostAsync($"/api/workorders/{order.Id}/aggregate", null);
            Assert.Equal(HttpStatusCode.OK, aggregated.StatusCode);

            var detail = await ApiTestHelpers.DetailAsync(client, order.Id);
            var sscc = detail.PackingUnits.SelectMany(p => new[] { p }.Concat(p.Children)).Select(u => u.SSCC).ToList();
            Assert.NotEmpty(sscc);
            Assert.All(sscc, s => Assert.DoesNotContain(s, seededSscc));
            Assert.All(sscc, s => Assert.True(SSCCGenerator.ValidateSSCC(s)));
        }
    }

    [Fact]
    public async Task Stats_AreOpen_AndAddUpToTheWorkOrdersThemselves()
    {
        var client = _factory.CreateApiClient(withKey: false);
        var stats = await client.GetJsonAsync<StatsDto>("/api/stats");
        var orders = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!;
        var details = new List<WorkOrderDetailDto>();
        foreach (var order in orders)
            details.Add(await ApiTestHelpers.DetailAsync(client, order.Id));

        Assert.Equal(orders.Count, stats!.WorkOrders);
        Assert.Equal(orders.Count(o => o.Status == WorkOrderStatus.Created), stats.WorkOrdersCreated);
        Assert.Equal(orders.Count(o => o.Status == WorkOrderStatus.InProgress), stats.WorkOrdersInProgress);
        Assert.Equal(orders.Count(o => o.Status == WorkOrderStatus.Completed), stats.WorkOrdersCompleted);
        Assert.Equal(orders.Count(o => o.Status == WorkOrderStatus.Cancelled), stats.WorkOrdersCancelled);
        Assert.Equal(details.Sum(d => d.TotalSerials), stats.SerialNumbers);
        Assert.Equal(details.Sum(d => d.AggregatedSerials), stats.Aggregated);
        Assert.Equal(details.Sum(d => d.TotalBoxes), stats.Boxes);
        Assert.Equal(details.Sum(d => d.TotalPallets), stats.Pallets);
        Assert.Equal(details.Sum(d => d.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Rejected)), stats.Rejected);
        Assert.InRange(stats.SerialNumbers, 5_000, 8_000);
    }
}

public class StatsEndpointTests
{
    [Fact]
    public async Task OnAnEmptyishDatabase_CountsOnlyWhatIsNotDeleted()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        // The model seed has one work order without serials
        var stats = await client.GetJsonAsync<StatsDto>("/api/stats");
        Assert.Equal(1, stats!.WorkOrders);
        Assert.Equal(1, stats.WorkOrdersCreated);
        Assert.Equal(0, stats.SerialNumbers);

        var customer = await ApiTestHelpers.CreateCustomerAsync(client);
        var product = await ApiTestHelpers.CreateProductAsync(client, customer.Id);
        var order = await ApiTestHelpers.CreateWorkOrderAsync(client, product.Id, quantity: 8);
        await ApiTestHelpers.VerifyAllAsync(client, order.Id);
        await client.PostAsync($"/api/workorders/{order.Id}/aggregate", null);

        stats = await client.GetJsonAsync<StatsDto>("/api/stats");
        Assert.Equal(2, stats!.WorkOrders);
        Assert.Equal(1, stats.WorkOrdersCompleted);
        Assert.Equal(8 - stats.Rejected, stats.Aggregated);
        Assert.True(stats.Boxes >= 1);

        await client.DeleteAsync($"/api/workorders/{order.Id}");
        stats = await client.GetJsonAsync<StatsDto>("/api/stats");
        Assert.Equal(1, stats!.WorkOrders);
        Assert.Equal(0, stats.SerialNumbers);
        Assert.Equal(0, stats.Boxes);
    }
}
