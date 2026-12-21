using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trackflow.Application.Services;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>
/// A request whose client goes away is cancelled end to end: the token reaches the database calls, nothing of a
/// cancelled write stays behind, and the cancelled request is answered with 499 without an error in the log. The 499 and
/// the quiet log come from the framework (the exception handler middleware treats an OperationCanceledException of an
/// aborted request as the end of the request, not as a fault); the API needs no handler of its own for it.
/// The tests stop a request at a chosen database command, cancel the client at that moment, and then wait on the
/// command with the token that EF Core was given: if any layer did not forward the token, that wait does not end
/// and the request does not finish as cancelled.
/// </summary>
public class CancellationTests
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Read_CancelledByTheClient_StopsAtTheDatabase_Answers499_AndLogsNoError()
    {
        using var host = new CancellationHost();
        var workOrder = await CreateWorkOrderAsync(host.Client, SeedProduct1Id, quantity: 3);

        var run = await host.RunCancelledAsync(HttpMethod.Get, $"/api/workorders/{workOrder.Id}/detail", sql => sql.Contains("SELECT"));

        Assert.True(run.TokenReachedTheDatabase, "the request token must be the one EF Core receives");
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, run.ServerStatus);
        Assert.Null(run.EscapedException);
        host.Logs.AssertNoErrors();
    }

    [Fact]
    public async Task Write_CancelledMidTransaction_LeavesNoPartialRows()
    {
        using var host = new CancellationHost();
        var before = await host.CountsAsync();

        // The work order row is written first, the serials come in the same SaveChanges: stop at the serial insert
        var run = await host.RunCancelledAsync(HttpMethod.Post, "/api/workorders", sql => sql.Contains("INSERT INTO \"SerialNumbers\""),
            JsonContent.Create(new CreateWorkOrderDto
            {
                ProductId = SeedProduct1Id, Quantity = 5, LotNumber = "CANCEL-1", ExpiryDate = new DateOnly(2028, 1, 31),
                SerialStart = 9000, BoxCapacity = 2, PalletCapacity = 2
            }));

        Assert.True(run.TokenReachedTheDatabase);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, run.ServerStatus);
        Assert.Equal(before, await host.CountsAsync());
        host.Logs.AssertNoErrors();
    }

    [Fact]
    public async Task Write_WithoutAParentLock_CancelledAtTheInsert_LeavesNoRow_AndLogsNoError()
    {
        using var host = new CancellationHost();
        var before = await host.CountsAsync();

        var run = await host.RunCancelledAsync(HttpMethod.Post, "/api/customers", sql => sql.Contains("INSERT INTO \"Customers\""),
            JsonContent.Create(new CreateCustomerDto { CompanyName = "Cancelled Ltd", GLN = NewGln() }));

        Assert.True(run.TokenReachedTheDatabase);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, run.ServerStatus);
        Assert.Equal(before, await host.CountsAsync());
        host.Logs.AssertNoErrors();
    }

    [Fact]
    public async Task Aggregation_CancelledAfterItClearedTheOldPacking_RollsBackToTheOldState()
    {
        using var host = new CancellationHost();
        var workOrder = await CreateWorkOrderAsync(host.Client, SeedProduct1Id, quantity: 6, boxCapacity: 2, palletCapacity: 2);
        await VerifyAllAsync(host.Client, workOrder.Id);
        var serialIds = (await DetailAsync(host.Client, workOrder.Id)).SerialNumbers.Select(s => s.Id).ToList();
        // One box exists already: aggregating replaces it, so the request resets its serials and soft-deletes it first
        var box = await host.Client.PostAsJsonAsync($"/api/workorders/{workOrder.Id}/boxes", serialIds.Take(2));
        Assert.Equal(HttpStatusCode.Created, box.StatusCode);
        var before = await host.CountsAsync();
        var packingBefore = await host.PackingAsync(workOrder.Id);
        var statusesBefore = (await DetailAsync(host.Client, workOrder.Id)).SerialNumbers.Select(s => s.Status).ToList();

        // Cancel at the SSCC counter update: the old packing is already undone, the new one not yet stored
        var run = await host.RunCancelledAsync(HttpMethod.Post, $"/api/workorders/{workOrder.Id}/aggregate",
            sql => sql.Contains("UPDATE \"SsccCounters\""));

        Assert.True(run.TokenReachedTheDatabase);
        Assert.Equal(StatusCodes.Status499ClientClosedRequest, run.ServerStatus);
        Assert.Equal(before, await host.CountsAsync());
        Assert.Equal(packingBefore, await host.PackingAsync(workOrder.Id));
        var detail = await DetailAsync(host.Client, workOrder.Id);
        Assert.Equal(statusesBefore, detail.SerialNumbers.Select(s => s.Status).ToList());
        Assert.Equal(2, detail.SerialNumbers.Count(s => s.Status == SerialNumberStatus.Aggregated));
        Assert.NotEqual(WorkOrderStatus.Completed, detail.Status);
        host.Logs.AssertNoErrors();
    }

    [Fact]
    public async Task AnUnrelatedFailure_IsStillLoggedAsAnError_AndAnswers500()
    {
        // Control for the log assertions above: the capture does see an error when there is one
        using var host = new CancellationHost();
        host.Probe.FailNextWith(sql => sql.Contains("SELECT"), new InvalidOperationException("boom"));

        var response = await host.Client.GetAsync("/api/customers");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(host.Logs.Entries, e => e.Level >= LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task AnAbortedRequest_EndingInAProviderException_Answers499_WithOneInformationLine_AndNoErrorOrWarning()
    {
        using var host = new CancellationHost();
        var workOrder = await CreateWorkOrderAsync(host.Client, SeedProduct1Id, quantity: 3);
        var before = host.Logs.Entries.Count;
        // The shape SqlClient produces for a cancelled save: its own exception, wrapped by EF Core
        var sqlClientShape = new DbUpdateException(
            "An error occurred while saving the entity changes.", new InvalidOperationException("Operation cancelled by user."));

        var run = await host.RunCancelledAsync(HttpMethod.Get, $"/api/workorders/{workOrder.Id}/detail",
            _ => true, thenThrow: sqlClientShape);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, run.ServerStatus);
        Assert.Null(run.EscapedException);
        var entries = host.Logs.Entries.Skip(before).ToList();
        Assert.DoesNotContain(entries, e => e.Level >= LogLevel.Warning);
        var line = Assert.Single(entries, e => e.Category == typeof(Trackflow.API.Hosting.RequestAbortedExceptionHandler).FullName);
        Assert.Equal(LogLevel.Information, line.Level);
        Assert.Contains("DbUpdateException", line.Message);
        Assert.Contains($"/api/workorders/{workOrder.Id}/detail", line.Message);
        Assert.Null(line.Exception);
    }

    [Fact]
    public async Task TheSameProviderException_OnALiveRequest_Answers500_AndLogsAnError()
    {
        using var host = new CancellationHost();
        host.Probe.FailNextWith(sql => sql.Contains("SELECT"), new DbUpdateException(
            "An error occurred while saving the entity changes.", new InvalidOperationException("Operation cancelled by user.")));

        var response = await host.Client.GetAsync("/api/customers");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains(host.Logs.Entries, e => e.Level >= LogLevel.Error && e.Exception is DbUpdateException);
        Assert.DoesNotContain(host.Logs.Entries, e => e.Category == typeof(Trackflow.API.Hosting.RequestAbortedExceptionHandler).FullName);
    }

    [Fact]
    public async Task ACancellationWhileTheClientIsStillConnected_IsNotMistakenForADisconnect()
    {
        using var host = new CancellationHost();
        host.Probe.FailNextWith(sql => sql.Contains("SELECT"), new OperationCanceledException("internal timeout"));

        var response = await host.Client.GetAsync("/api/customers");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public async Task ParentLock_ACancelledToken_RollsTheUnitOfWorkBack()
    {
        using var db = new TestDb();
        using var cts = new CancellationTokenSource();
        var customerId = Guid.NewGuid();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Context.WithParentLockAsync<Domain.Entities.Customer, int>(TestDb.SeedCustomerId, async () =>
            {
                db.Context.Customers.Add(new Domain.Entities.Customer { Id = customerId, CompanyName = "Gone", GLN = NewGln() });
                await db.Context.SaveChangesAsync();
                cts.Cancel();
                cts.Token.ThrowIfCancellationRequested();
                return 1;
            }, () => 0, cancellationToken: cts.Token));

        db.Context.ChangeTracker.Clear();
        Assert.False(await db.Context.Customers.AnyAsync(c => c.Id == customerId));
    }

    [Fact]
    public async Task ParentLock_AnAlreadyCancelledToken_DoesNotRunTheWork()
    {
        using var db = new TestDb();
        var ran = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Context.WithParentLockAsync<Domain.Entities.Customer, int>(TestDb.SeedCustomerId, () =>
            {
                ran = true;
                return Task.FromResult(1);
            }, () => 0, cancellationToken: new CancellationToken(canceled: true)));

        Assert.False(ran);
    }

    [Fact]
    public async Task Printer_ACancelledToken_StopsBeforeTheSerialChanges()
    {
        using var db = new TestDb();
        var workOrder = await db.CreateWorkOrderAsync(quantity: 2);
        var serials = await db.SerialsAsync(workOrder.Id);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            db.Printer().PrintBatchAsync(workOrder.Id, cancellationToken: new CancellationToken(canceled: true)));

        Assert.All(await db.SerialsAsync(workOrder.Id), s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
        Assert.Equal(2, serials.Count);
    }

    [Fact]
    public void EveryAsyncControllerAction_TakesACancellationToken()
    {
        var actions = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute), inherit: true).Length > 0)
            .ToList();

        var asyncWithoutToken = actions
            .Where(m => typeof(Task).IsAssignableFrom(m.ReturnType) && m.GetParameters().All(p => p.ParameterType != typeof(CancellationToken)))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();
        var synchronous = actions
            .Where(m => !typeof(Task).IsAssignableFrom(m.ReturnType))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .Order()
            .ToList();

        Assert.Empty(asyncWithoutToken);
        // The three actions that compute in memory and never await anything have nothing to cancel
        Assert.Equal(new[] { "CustomersController.GenerateGLN", "GS1Controller.Parse", "MetaController.Get" }, synchronous);
    }

    /// <summary>The real API on SQLite in memory with a probe in the database pipeline and a log capture.</summary>
    private sealed class CancellationHost : IDisposable
    {
        private readonly ApiFactory _factory;

        public CommandProbe Probe { get; } = new();
        public CapturedLogs Logs { get; } = new();
        public HttpClient Client { get; }
        public ServerOutcome Outcome { get; } = new();
        public AbortThenThrowFilter AbortThenThrow { get; } = new();

        public CancellationHost()
        {
            _factory = new ApiFactory(null);
            var configured = _factory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureLogging(logging => logging.AddProvider(Logs));
                builder.ConfigureServices(services =>
                {
                    services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(Probe));
                    services.AddSingleton<IStartupFilter>(new OutcomeStartupFilter(Outcome));
                    services.Configure<MvcOptions>(options => options.Filters.Add(AbortThenThrow));
                });
            });
            Client = configured.CreateClient();
            _configured = configured;
        }

        private readonly WebApplicationFactory<Program> _configured;

        public async Task<CancelledRun> RunCancelledAsync(HttpMethod method, string url, Func<string, bool> stopAt, HttpContent? content = null, Exception? thenThrow = null)
        {
            using var clientCancel = new CancellationTokenSource();
            if (thenThrow is null)
                Probe.CancelAt(stopAt, clientCancel);
            else
                AbortThenThrow.Arm(clientCancel, thenThrow);
            Outcome.Reset();

            using var request = new HttpRequestMessage(method, url) { Content = content };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client.SendAsync(request, clientCancel.Token));
            await Outcome.Completed.WaitAsync(WaitLimit);

            return new CancelledRun(Probe.TokenReachedTheDatabase, Outcome.Status, Outcome.Escaped);
        }

        public async Task<(int Customers, int Products, int WorkOrders, int Serials, int PackingUnits, long Counters)> CountsAsync()
        {
            using var scope = _configured.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return (
                await db.Customers.IgnoreQueryFilters().CountAsync(),
                await db.Products.IgnoreQueryFilters().CountAsync(),
                await db.WorkOrders.IgnoreQueryFilters().CountAsync(),
                await db.SerialNumbers.IgnoreQueryFilters().CountAsync(),
                await db.PackingUnits.IgnoreQueryFilters().CountAsync(),
                await db.SsccCounters.SumAsync(c => c.NextReference));
        }

        /// <summary>Live packing units of a work order (id, SSCC, parent) in a stable order, plus how many are soft-deleted.</summary>
        public async Task<string> PackingAsync(Guid workOrderId)
        {
            using var scope = _configured.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var units = await db.PackingUnits.IgnoreQueryFilters().Where(p => p.WorkOrderId == workOrderId)
                .OrderBy(p => p.SSCC).Select(p => p.Id + "/" + p.SSCC + "/" + p.ParentId + "/" + p.IsDeleted).ToListAsync();
            return string.Join(";", units);
        }

        public void Dispose()
        {
            Client.Dispose();
            _configured.Dispose();
            _factory.Dispose();
        }
    }

    /// <summary>
    /// Stands in for a provider that reports a cancelled command with its own exception type (SqlClient: a SqlException
    /// that EF Core wraps): when armed, the next action aborts the client, waits until the request knows, and throws it.
    /// It throws from MVC, so EF Core does not log the failure on its way up and only the API's own handling is observed.
    /// </summary>
    private sealed class AbortThenThrowFilter : IAsyncActionFilter
    {
        private CancellationTokenSource? _clientCancel;
        private Exception? _exception;

        public void Arm(CancellationTokenSource clientCancel, Exception exception)
        {
            _clientCancel = clientCancel;
            _exception = exception;
        }

        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            if (_exception is not { } exception)
            {
                await next();
                return;
            }

            _exception = null;
            _clientCancel!.Cancel();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), context.HttpContext.RequestAborted);
            }
            catch (OperationCanceledException)
            {
            }

            throw exception;
        }
    }

    private sealed record CancelledRun(bool TokenReachedTheDatabase, int? ServerStatus, Exception? EscapedException);

    /// <summary>What the outermost middleware saw of a request: its status and whether an exception escaped the pipeline.</summary>
    private sealed class ServerOutcome
    {
        private TaskCompletionSource _completed = NewSource();

        public int? Status { get; private set; }
        public Exception? Escaped { get; private set; }
        public Task Completed => _completed.Task;

        public void Reset()
        {
            Status = null;
            Escaped = null;
            _completed = NewSource();
        }

        public void Finish(int? status, Exception? escaped)
        {
            Status = status;
            Escaped = escaped;
            _completed.TrySetResult();
        }

        private static TaskCompletionSource NewSource() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class OutcomeStartupFilter(ServerOutcome outcome) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                try
                {
                    await nextMiddleware();
                    outcome.Finish(context.Response.StatusCode, null);
                }
                catch (Exception e)
                {
                    outcome.Finish(null, e);
                    throw;
                }
            });
            next(app);
        };
    }

    /// <summary>
    /// Sees every database command. Armed with a match, it cancels the client when the command comes up and then holds the
    /// command until the cancellation token it was handed ends; when that token never ends, the hold times out.
    /// </summary>
    private sealed class CommandProbe : DbCommandInterceptor
    {
        private Func<string, bool>? _match;
        private CancellationTokenSource? _clientCancel;
        private Exception? _failWith;

        public bool TokenReachedTheDatabase { get; private set; }

        public void CancelAt(Func<string, bool> match, CancellationTokenSource clientCancel)
        {
            TokenReachedTheDatabase = false;
            _failWith = null;
            _clientCancel = clientCancel;
            _match = match;
        }

        public void FailNextWith(Func<string, bool> match, Exception exception)
        {
            _clientCancel = null;
            _failWith = exception;
            _match = match;
        }

        private async Task OnCommandAsync(DbCommand command, CancellationToken cancellationToken)
        {
            var match = _match;
            if (match is null || !match(command.CommandText))
                return;
            _match = null;

            if (_failWith is { } failure)
                throw failure;

            _clientCancel!.Cancel();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TokenReachedTheDatabase = true;
                throw;
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await OnCommandAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await OnCommandAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            await OnCommandAsync(command, cancellationToken);
            return result;
        }
    }

    private sealed record LogEntry(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly List<LogEntry> _entries = [];

        public IReadOnlyList<LogEntry> Entries
        {
            get
            {
                lock (_entries)
                    return _entries.ToList();
            }
        }

        /// <summary>No error-level entry, and no entry at all that carries a cancellation exception.</summary>
        public void AssertNoErrors()
        {
            var entries = Entries;
            Assert.DoesNotContain(entries, e => e.Level >= LogLevel.Error);
            Assert.DoesNotContain(entries, e => e.Level >= LogLevel.Warning && e.Exception is OperationCanceledException);
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturedLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner._entries)
                    owner._entries.Add(new LogEntry(category, logLevel, formatter(state, exception), exception));
            }
        }
    }
}
