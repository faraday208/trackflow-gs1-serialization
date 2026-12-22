using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Trackflow.API.Demo;
using Trackflow.API.Hosting;
using Trackflow.Application.GS1;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

public class DemoScheduleTests
{
    private static DateTimeOffset At(int day, int hour, int minute = 0) =>
        new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void BeforeTheHour_IsToday() =>
        Assert.Equal(At(21, 3), DemoSchedule.NextResetAfter(At(21, 2, 59), 3));

    [Fact]
    public void AtTheHour_IsTomorrow_NeverTheSameInstant() =>
        Assert.Equal(At(22, 3), DemoSchedule.NextResetAfter(At(21, 3), 3));

    [Fact]
    public void AfterTheHour_IsTomorrow() =>
        Assert.Equal(At(22, 3), DemoSchedule.NextResetAfter(At(21, 23, 59), 3));

    [Fact]
    public void HourZero_AndYearEnd()
    {
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), DemoSchedule.NextResetAfter(At(31, 10), 0));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 23, 0, 0, TimeSpan.Zero), DemoSchedule.NextResetAfter(At(31, 23), 23));
    }

    [Fact]
    public void OtherOffsets_AreConvertedToUtc() =>
        // 01:30 at UTC+2 is 23:30 UTC on the 20th: the next 03:00 UTC is the 21st
        Assert.Equal(At(21, 3), DemoSchedule.NextResetAfter(new DateTimeOffset(2026, 12, 21, 1, 30, 0, TimeSpan.FromHours(2)), 3));
}

public class DemoOptionsTests
{
    [Fact]
    public void Defaults_AreOffAndValid()
    {
        var demo = new DemoOptions();
        demo.Validate();
        Assert.False(demo.Enabled);
        Assert.False(demo.AllowResetOnSqlServer);
        Assert.Equal(3, demo.ResetHourUtc);
    }

    [Theory]
    [InlineData(-1, 30, 15)]
    [InlineData(24, 30, 15)]
    [InlineData(3, 0, 15)]
    [InlineData(3, 30, 0)]
    public void Validate_RejectsOutOfRangeValues(int hour, int drain, int retry) =>
        Assert.Throws<InvalidOperationException>(() => new DemoOptions
        {
            ResetHourUtc = hour, ResetDrainTimeoutSeconds = drain, ResetRetryMinutes = retry
        }.Validate());
}

public class DemoResetGateTests
{
    [Fact]
    public async Task Close_WaitsForRunningRequests_ThenRefusesNewOnes()
    {
        var gate = new DemoResetGate(TimeProvider.System);
        Assert.True(gate.TryEnter());

        var closing = gate.CloseAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.False(closing.IsCompleted);
        Assert.True(gate.IsClosed);
        Assert.False(gate.TryEnter());

        gate.Exit();
        Assert.True(await closing);
        gate.Open();
        Assert.True(gate.TryEnter());
    }

    [Fact]
    public async Task Close_WithoutRunningRequests_CompletesAtOnce_AndCannotBeClosedTwice()
    {
        var gate = new DemoResetGate(TimeProvider.System);
        Assert.True(await gate.CloseAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.CloseAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task Close_TimeoutReopensTheGate()
    {
        var time = new FakeTimeProvider();
        var gate = new DemoResetGate(time);
        Assert.True(gate.TryEnter()); // a request that never ends

        var closing = gate.CloseAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(31));

        Assert.False(await closing);
        Assert.False(gate.IsClosed);
        Assert.True(gate.TryEnter());
    }

    [Fact]
    public async Task Close_CancelledReopensTheGate()
    {
        var gate = new DemoResetGate(TimeProvider.System);
        Assert.True(gate.TryEnter());
        using var cts = new CancellationTokenSource();

        var closing = gate.CloseAsync(TimeSpan.FromMinutes(1), cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closing);
        Assert.False(gate.IsClosed);
    }
}

public class DemoResetServiceTests
{
    private sealed class FakeReset : IDemoReset
    {
        private readonly Func<int, Exception?> _failure;
        public int Calls;
        public List<DateTimeOffset> At { get; } = new();
        private readonly FakeTimeProvider _time;

        public FakeReset(FakeTimeProvider time, Func<int, Exception?>? failure = null)
        {
            _time = time;
            _failure = failure ?? (_ => null);
        }

        public Task ResetAsync(CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref Calls);
            At.Add(_time.GetUtcNow());
            var failure = _failure(call);
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
    }

    private sealed class ListLogger : ILogger<DemoResetService>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Messages)
                Messages.Add($"{logLevel}: {formatter(state, exception)}");
        }

        public int Count(string text)
        {
            lock (Messages)
                return Messages.Count(m => m.Contains(text));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "condition not reached");
    }

    // Since .NET 10 BackgroundService.StartAsync returns before ExecuteAsync has run, so the first schedule log (and the
    // timer behind it) appears asynchronously; before .NET 10 it was already there when StartAsync returned.
    /// <summary>
    /// A fake clock that counts the timers created on it. The service logs "Next demo reset" before it registers its
    /// timer, so a test that advances the clock right after the log can advance it before the timer exists and the
    /// timer then never fires. Waiting for the timer itself closes that window.
    /// </summary>
    private sealed class CountingTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private int _timers;
        public int Timers => Volatile.Read(ref _timers);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timers); // after the timer is registered with the clock
            return timer;
        }
    }

    private static Task WaitForTimersAsync(CountingTimeProvider time, int count) => WaitUntilAsync(() => time.Timers >= count);

    // Since .NET 10 BackgroundService.StartAsync returns before ExecuteAsync has run, so the first timer
    // appears asynchronously; before .NET 10 it was already there when StartAsync returned.
    private static async Task StartAndWaitForFirstScheduleAsync(DemoResetService service, CountingTimeProvider time)
    {
        await service.StartAsync(CancellationToken.None);
        await WaitForTimersAsync(time, 1);
    }

    private static DemoResetService Create(FakeTimeProvider time, IDemoReset reset, ListLogger log, int hour = 3) =>
        new(reset, new DemoOptions { Enabled = true, ResetHourUtc = hour, ResetRetryMinutes = 15 }, time, log);

    [Fact]
    public async Task RunsOncePerDay_AtTheConfiguredUtcHour()
    {
        var time = new CountingTimeProvider(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var reset = new FakeReset(time);
        var log = new ListLogger();
        var service = Create(time, reset, log);

        await StartAndWaitForFirstScheduleAsync(service, time);
        Assert.Equal(1, log.Count("Next demo reset"));

        time.Advance(TimeSpan.FromHours(16)); // 02:00
        await Task.Delay(50);
        Assert.Equal(0, reset.Calls);

        time.Advance(TimeSpan.FromHours(1)); // 03:00
        await WaitUntilAsync(() => reset.Calls == 1);
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero), reset.At[0]);

        await WaitForTimersAsync(time, 2);
        Assert.Equal(2, log.Count("Next demo reset"));
        time.Advance(TimeSpan.FromHours(24));
        await WaitUntilAsync(() => reset.Calls == 2);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 3, 0, 0, TimeSpan.Zero), reset.At[1]);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AFailedReset_IsLoggedAndRetriedAfterTheRetryDelay()
    {
        var time = new CountingTimeProvider(new DateTimeOffset(2026, 12, 21, 2, 0, 0, TimeSpan.Zero));
        var reset = new FakeReset(time, call => call == 1 ? new IOException("disk full") : null);
        var log = new ListLogger();
        var service = Create(time, reset, log);

        await StartAndWaitForFirstScheduleAsync(service, time);
        time.Advance(TimeSpan.FromHours(1));
        await WaitUntilAsync(() => reset.Calls == 1);
        await WaitUntilAsync(() => log.Count("Demo reset failed") == 1);
        await WaitForTimersAsync(time, 2); // the retry delay

        time.Advance(TimeSpan.FromMinutes(14));
        await Task.Delay(50);
        Assert.Equal(1, reset.Calls);

        time.Advance(TimeSpan.FromMinutes(1));
        await WaitUntilAsync(() => reset.Calls == 2);
        await WaitForTimersAsync(time, 3); // the next daily schedule
        Assert.Equal(2, log.Count("Next demo reset"));
        Assert.Equal(1, log.Count("Demo reset failed"));

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ARefusedReset_EndsTheSchedule()
    {
        var time = new CountingTimeProvider(new DateTimeOffset(2026, 12, 21, 2, 0, 0, TimeSpan.Zero));
        var reset = new FakeReset(time, _ => new DemoResetRefusedException("refusing"));
        var log = new ListLogger();
        var service = Create(time, reset, log);

        await StartAndWaitForFirstScheduleAsync(service, time);
        time.Advance(TimeSpan.FromHours(1));
        await WaitUntilAsync(() => log.Count("The daily reset is disabled") == 1);

        time.Advance(TimeSpan.FromDays(3));
        await Task.Delay(50);
        Assert.Equal(1, reset.Calls);

        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Stopping_EndsTheWaitWithoutResetting()
    {
        var time = new CountingTimeProvider(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var reset = new FakeReset(time);
        var service = Create(time, reset, new ListLogger());

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(0, reset.Calls);
    }
}

public class DemoSeederTests
{
    [Fact]
    public void Identifiers_AreValidGs1Numbers_OnExampleOrReservedPrefixes()
    {
        var gs1 = new GS1Service();
        Assert.Equal(3, DemoSeeder.Glns.Count);
        Assert.All(DemoSeeder.Glns, gln => Assert.True(gs1.ValidateGLN(gln)));
        Assert.Equal(["0614141", "9501101", "9521234"], DemoSeeder.Glns.Select(g => g[..7]));
        Assert.True(gs1.ValidateGTIN(DemoSeeder.Gtin));
        Assert.StartsWith("0614141", DemoSeeder.Gln);
        Assert.Equal(14, DemoSeeder.Gtin.Length);
        Assert.Equal("Norlavia Pharma Ltd.", DemoSeeder.CustomerName);
        Assert.Equal("Paracetamol 500 mg, 20 tablets", DemoSeeder.ProductName);
    }

    [Fact]
    public async Task SeedIfEmpty_OnlySeedsOnce_AndRetiresTheModelSeedRows()
    {
        using var db = new TestDb();
        Assert.True(await DemoSeeder.IsEmptyAsync(db.Context)); // the model seed does not count

        var seeder = new DemoSeeder();
        Assert.True(await seeder.SeedIfEmptyAsync(db.Context));
        Assert.False(await DemoSeeder.IsEmptyAsync(db.Context));
        Assert.False(await seeder.SeedIfEmptyAsync(db.Context));

        // Only the demo data is visible; the model seed's company, products and work order are soft deleted
        Assert.Equal(DemoSeeder.Glns.OrderBy(g => g), (await db.Context.Customers.ToListAsync()).Select(c => c.GLN).OrderBy(g => g));
        Assert.DoesNotContain(await db.Context.Products.ToListAsync(), p => p.Name.StartsWith("Demo Product"));
        Assert.DoesNotContain(await db.Context.WorkOrders.ToListAsync(), w => w.LotNumber == "LOT001");
        Assert.Equal(1, await db.Context.WorkOrders.IgnoreQueryFilters().CountAsync(w => w.LotNumber == "LOT001" && w.IsDeleted));
    }

    [Fact]
    public async Task Featured_IsASmallTidyCompletedOrder_AndFreshIsNotStarted()
    {
        using var db = new TestDb();
        await new DemoSeeder().SeedIfEmptyAsync(db.Context);

        var product = await db.Context.Products.SingleAsync(p => p.GTIN == DemoSeeder.Gtin);
        Assert.Equal(DemoSeeder.ProductName, product.Name);
        var workOrders = await db.Context.WorkOrders.Where(w => w.ProductId == product.Id).OrderBy(w => w.SerialStart).ToListAsync();
        Assert.Equal(2, workOrders.Count);

        var packed = workOrders[0];
        Assert.Equal(DemoSeeder.PackedLot, packed.LotNumber);
        Assert.Equal(WorkOrderStatus.Completed, packed.Status);
        Assert.Equal(DemoSeeder.PackedQuantity, packed.Quantity);
        var detail = await db.WorkOrders.GetDetailAsync(packed.Id);
        Assert.All(detail!.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Aggregated, s.Status));
        Assert.Equal(3, detail.TotalBoxes);
        Assert.Equal(2, detail.TotalPallets);
        Assert.Equal(DemoSeeder.PackedQuantity, detail.AggregatedSerials);
        Assert.All(detail.PackingUnits.SelectMany(p => new[] { p }.Concat(p.Children)),
            u => Assert.Matches("^[0-9]{18}$", u.SSCC));

        var fresh = workOrders[1];
        Assert.Equal(DemoSeeder.FreshLot, fresh.LotNumber);
        Assert.Equal(WorkOrderStatus.Created, fresh.Status);
        var freshDetail = await db.WorkOrders.GetDetailAsync(fresh.Id);
        Assert.Equal(DemoSeeder.FreshQuantity, freshDetail!.SerialNumbers.Count);
        Assert.All(freshDetail.SerialNumbers, s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
        Assert.True(freshDetail.ExpiryDate > DateOnly.FromDateTime(DateTime.UtcNow));

        // The featured order is the newest completed one, which is what the panel's landing page picks
        var newestCompleted = await db.Context.WorkOrders.Where(w => w.Status == WorkOrderStatus.Completed)
            .OrderByDescending(w => w.CreatedAt).FirstAsync();
        Assert.Equal(packed.Id, newestCompleted.Id);
    }

    [Fact]
    public async Task IsEmpty_IsFalseWhenOnlyADeletedCustomerExists()
    {
        using var db = new TestDb();
        var customer = await db.Customers.CreateAsync(new CreateCustomerDto { CompanyName = "gone", GLN = "4006381333931" });
        await db.Customers.DeleteAsync(customer.Id);

        Assert.False(await DemoSeeder.IsEmptyAsync(db.Context)); // never reseed over data somebody deleted on purpose
    }
}

/// <summary>The whole demo on a real SQLite file: startup seed, content served over HTTP, reset, 503 during the swap.</summary>
public class DemoApiTests : IClassFixture<DemoApiTests.DemoFactory>
{
    public sealed class DemoFactory : IDisposable
    {
        public ConfiguredApiFactory Factory { get; } = new(new() { ["Demo:Enabled"] = "true" });
        public DemoFactory() => Factory.CreateClient(); // starts the host: schema and seed
        public void Dispose() => Factory.Dispose();
    }

    private readonly ConfiguredApiFactory _factory;

    public DemoApiTests(DemoFactory fixture)
    {
        _factory = fixture.Factory;
    }

    [Fact]
    public async Task StartupSeed_IsServedOverHttp_IncludingDataMatrixAndEpcis()
    {
        var client = _factory.CreateApiClient(withKey: false);
        var customers = await client.GetJsonAsync<List<CustomerDto>>("/api/customers");
        Assert.Contains(customers!, c => c.GLN == DemoSeeder.Gln);

        var workOrders = await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders");
        var packed = workOrders!.Single(w => w.LotNumber == DemoSeeder.PackedLot);
        Assert.Equal(WorkOrderStatus.Completed, packed.Status);
        Assert.Contains(workOrders!, w => w.LotNumber == DemoSeeder.FreshLot && w.Status == WorkOrderStatus.Created);

        var detail = await client.GetJsonAsync<WorkOrderDetailDto>($"/api/workorders/{packed.Id}/detail");
        var svg = await client.GetAsync($"/api/serialization/{detail!.SerialNumbers[0].Id}/datamatrix");
        Assert.Equal(HttpStatusCode.OK, svg.StatusCode);
        Assert.Contains("<svg", await svg.Content.ReadAsStringAsync());

        var epcis = await client.GetAsync($"/api/workorders/{packed.Id}/epcis");
        Assert.Equal(HttpStatusCode.OK, epcis.StatusCode);
        using var document = JsonDocument.Parse(await epcis.Content.ReadAsStringAsync());
        var events = document.RootElement.GetProperty("epcisBody").GetProperty("eventList");
        Assert.True(events.GetArrayLength() >= 3); // commissioning, inspection, packing
    }

    [Fact]
    public async Task Swagger_DescribesTheDemo_WithoutRevealingTheKey()
    {
        var client = _factory.CreateApiClient(withKey: false);
        var json = await client.GetStringAsync("/swagger/v1/swagger.json");

        var description = JsonDocument.Parse(json).RootElement.GetProperty("info").GetProperty("description").GetString()!;
        Assert.Contains("Public demo", description);
        Assert.Contains("reset every day", description);
        Assert.Contains("Authorize", description);
        Assert.DoesNotContain(ConfiguredApiFactory.ApiKey, json);
    }

    [Fact]
    public async Task GateClosed_AnswersCleanly503WithRetryAfter_ExceptLiveness()
    {
        var gate = _factory.Services.GetRequiredService<DemoResetGate>();
        var client = _factory.CreateApiClient();
        Assert.True(await gate.CloseAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
        try
        {
            foreach (var path in new[] { "/api/customers", "/health/ready", "/swagger/v1/swagger.json" })
            {
                var response = await client.GetAsync(path);
                await ApiTestHelpers.AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable);
                Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
                Assert.True(response.Headers.RetryAfter?.Delta >= TimeSpan.FromSeconds(1));
            }

            var write = await client.PostAsJsonAsync("/api/customers", new CreateCustomerDto { CompanyName = "x", GLN = ApiTestHelpers.NewGln() });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, write.StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);

            // The panel's own files sit in front of the gate: the page loads during a reset and its API calls then report the 503
            var panel = await client.GetAsync("/");
            Assert.Equal(HttpStatusCode.OK, panel.StatusCode);
            Assert.Equal("text/html", panel.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            gate.Open();
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
    }
}

/// <summary>Resets change the database, so each test has its own host.</summary>
public class DemoResetTests
{
    private static ConfiguredApiFactory NewDemo(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { ["Demo:Enabled"] = "true" };
        if (extra is not null)
            foreach (var (key, value) in extra)
                settings[key] = value;
        return new ConfiguredApiFactory(settings);
    }

    [Fact]
    public async Task Reset_RemovesVisitorData_AndReseeds()
    {
        using var factory = NewDemo();
        var client = factory.CreateApiClient();
        var visitor = await ApiTestHelpers.CreateCustomerAsync(client, "visitor");
        await ApiTestHelpers.CreateProductAsync(client, visitor.Id);
        var listBefore = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!;
        var workOrdersBefore = listBefore.Count;
        var before = listBefore.Single(w => w.LotNumber == DemoSeeder.PackedLot);

        await factory.Services.GetRequiredService<IDemoReset>().ResetAsync(CancellationToken.None);

        var customers = (await client.GetJsonAsync<List<CustomerDto>>("/api/customers"))!;
        Assert.DoesNotContain(customers, c => c.Id == visitor.Id);
        Assert.Contains(customers, c => c.GLN == DemoSeeder.Gln);
        Assert.Equal(DemoSeeder.Glns.Count, customers.Count); // the demo manufacturers only: the model seed customer is retired
        var workOrders = (await client.GetJsonAsync<List<WorkOrderDto>>("/api/workorders"))!;
        Assert.Equal(workOrdersBefore, workOrders.Count);
        var after = workOrders.Single(w => w.LotNumber == DemoSeeder.PackedLot);
        Assert.NotEqual(before.Id, after.Id); // really a new database, not the old rows
        Assert.Equal(WorkOrderStatus.Completed, after.Status);

        // the swap leaves no staging or write-ahead files behind, and the gate is open
        Assert.False(File.Exists(factory.DatabasePath + ".reset"));
        Assert.False(factory.Services.GetRequiredService<DemoResetGate>().IsClosed);
        // writes work on the new database
        await ApiTestHelpers.CreateCustomerAsync(client, "after reset");
    }

    [Fact]
    public async Task Reset_UnderTraffic_OnlyEverAnswers200Or503()
    {
        using var factory = NewDemo();
        var client = factory.CreateApiClient();
        using var stop = new CancellationTokenSource();
        var statuses = new List<HttpStatusCode>();

        var traffic = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var response = await client.GetAsync("/api/customers");
                lock (statuses)
                    statuses.Add(response.StatusCode);
                if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                    Assert.NotNull(response.Headers.RetryAfter);
            }
        });

        await Task.Delay(100);
        await factory.Services.GetRequiredService<IDemoReset>().ResetAsync(CancellationToken.None);
        await Task.Delay(100);
        stop.Cancel();
        await traffic;

        Assert.NotEmpty(statuses);
        Assert.All(statuses, s => Assert.True(s is HttpStatusCode.OK or HttpStatusCode.ServiceUnavailable, $"unexpected {(int)s}"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/customers")).StatusCode);
    }

    [Fact]
    public async Task Reset_WaitsForARunningRequest_AndGivesUpWhenItDoesNotFinish()
    {
        using var factory = NewDemo(new() { ["Demo:ResetDrainTimeoutSeconds"] = "1" });
        factory.CreateClient();
        var gate = factory.Services.GetRequiredService<DemoResetGate>();
        var customersBefore = (await factory.CreateApiClient().GetJsonAsync<List<CustomerDto>>("/api/customers"))!.Count;
        var visitor = await ApiTestHelpers.CreateCustomerAsync(factory.CreateApiClient(), "keep me");
        Assert.True(gate.TryEnter()); // a request that never finishes

        var resetting = factory.Services.GetRequiredService<IDemoReset>().ResetAsync(CancellationToken.None);
        // The drain timeout runs on the injected clock; keep advancing it until the reset reaches the wait and gives up
        while (!resetting.IsCompleted)
        {
            factory.Time.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(50);
        }

        await Assert.ThrowsAsync<TimeoutException>(() => resetting);

        // the old database is still the live one, and requests are served again
        Assert.False(gate.IsClosed);
        gate.Exit();
        var customers = (await factory.CreateApiClient().GetJsonAsync<List<CustomerDto>>("/api/customers"))!;
        Assert.Contains(customers, c => c.Id == visitor.Id);
        Assert.Equal(customersBefore + 1, customers.Count);
        Assert.False(File.Exists(factory.DatabasePath + ".reset"));
    }

    [Fact]
    public async Task Reset_FailureWhileBuilding_LeavesTheLiveDatabaseUntouched()
    {
        using var factory = NewDemo();
        var client = factory.CreateApiClient();
        var visitor = await ApiTestHelpers.CreateCustomerAsync(client, "survivor");
        Directory.CreateDirectory(factory.DatabasePath + ".reset"); // the staging path is unusable

        await Assert.ThrowsAnyAsync<Exception>(() =>
            factory.Services.GetRequiredService<IDemoReset>().ResetAsync(CancellationToken.None));

        var customers = (await client.GetJsonAsync<List<CustomerDto>>("/api/customers"))!;
        Assert.Contains(customers, c => c.Id == visitor.Id);
        Assert.False(factory.Services.GetRequiredService<DemoResetGate>().IsClosed);
    }

    [Fact]
    public async Task Reset_OnSqlServer_RefusesUnlessExplicitlyAllowed_AndNeverTouchesTheDatabase()
    {
        var scopes = new ThrowingScopeFactory();
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var gate = new DemoResetGate(TimeProvider.System);

        var refused = new DemoDatabaseReset(scopes, configuration, new DatabaseOptions { Provider = "SqlServer" },
            new DemoOptions { Enabled = true }, gate, new DemoSeeder(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DemoDatabaseReset>.Instance);
        await Assert.ThrowsAsync<DemoResetRefusedException>(() => refused.ResetAsync(CancellationToken.None));
        Assert.Equal(0, scopes.Used);
        Assert.False(gate.IsClosed);

        // default provider is SQL Server as well
        var byDefault = new DemoDatabaseReset(scopes, configuration, new DatabaseOptions(),
            new DemoOptions { Enabled = true }, gate, new DemoSeeder(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DemoDatabaseReset>.Instance);
        await Assert.ThrowsAsync<DemoResetRefusedException>(() => byDefault.ResetAsync(CancellationToken.None));

        // with the flag the guard lets it through (it then fails on our stand-in, proving it got that far), and the gate reopens
        var allowed = new DemoDatabaseReset(scopes, configuration, new DatabaseOptions { Provider = "SqlServer" },
            new DemoOptions { Enabled = true, AllowResetOnSqlServer = true }, gate, new DemoSeeder(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DemoDatabaseReset>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => allowed.ResetAsync(CancellationToken.None));
        Assert.Equal(1, scopes.Used);
        Assert.False(gate.IsClosed);
    }

    [Fact]
    public async Task Reset_NeedsAFileDatabase()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = "Data Source=:memory:" })
            .Build();
        var reset = new DemoDatabaseReset(new ThrowingScopeFactory(), configuration, new DatabaseOptions { Provider = "Sqlite" },
            new DemoOptions { Enabled = true }, new DemoResetGate(TimeProvider.System), new DemoSeeder(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DemoDatabaseReset>.Instance);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => reset.ResetAsync(CancellationToken.None));
        Assert.Contains("file database", e.Message);
    }

    [Fact]
    public async Task DemoOffByDefault_NothingIsSeededAndNoResetIsRegistered()
    {
        using var factory = new ConfiguredApiFactory();
        var client = factory.CreateApiClient();

        var customers = (await client.GetJsonAsync<List<CustomerDto>>("/api/customers"))!;
        Assert.DoesNotContain(customers, c => c.GLN == DemoSeeder.Gln);
        Assert.Null(factory.Services.GetService<IDemoReset>());
        Assert.DoesNotContain(factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => s is DemoResetService);

        var json = await client.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Equal("GS1 serialization and aggregation simulation API",
            JsonDocument.Parse(json).RootElement.GetProperty("info").GetProperty("description").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public void InvalidDemoSettings_StopTheApplication()
    {
        using var factory = NewDemo(new() { ["Demo:ResetHourUtc"] = "25" });
        var e = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Demo:ResetHourUtc", e.ToString());
    }

    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        public int Used;

        public IServiceScope CreateScope()
        {
            Used++;
            throw new InvalidOperationException("stand-in: no database in this test");
        }
    }
}
