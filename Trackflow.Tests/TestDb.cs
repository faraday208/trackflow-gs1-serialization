using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// Real relational database (SQLite in memory) so the unique indexes on GLN, GTIN, serial and SSCC are enforced.
/// Seed data from AppDbContext is applied (one customer, two products, one work order without serials).
/// </summary>
public sealed class TestDb : IDisposable
{
    public static readonly Guid SeedCustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid SeedProduct1Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid SeedProduct2Id = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private readonly SqliteConnection _connection;

    public AppDbContext Context { get; }
    public GS1Service GS1 { get; } = new();
    public WorkOrderService WorkOrders { get; }
    public AggregationService Aggregation { get; }
    public ProductService Products { get; }
    public CustomerService Customers { get; }

    public TestDb()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        Context = new AppDbContext(options);
        Context.Database.EnsureCreated();

        WorkOrders = new WorkOrderService(Context, GS1);
        Aggregation = new AggregationService(Context);
        Products = new ProductService(Context, GS1);
        Customers = new CustomerService(Context, GS1);
    }

    public Task<WorkOrderDto> CreateWorkOrderAsync(
        int quantity, int serialStart = 1, int boxCapacity = 10, int palletCapacity = 10,
        string lot = "LOT001", Guid? productId = null)
    {
        return WorkOrders.CreateAsync(new CreateWorkOrderDto
        {
            ProductId = productId ?? SeedProduct1Id,
            Quantity = quantity,
            LotNumber = lot,
            ExpiryDate = new DateTime(2027, 6, 30),
            SerialStart = serialStart,
            BoxCapacity = boxCapacity,
            PalletCapacity = palletCapacity
        });
    }

    /// <summary>Moves serials of a work order to Verified (the workflow normally does this via printer/camera).</summary>
    public async Task VerifyAsync(Guid workOrderId, int? count = null)
    {
        var query = Context.SerialNumbers
            .Where(s => s.WorkOrderId == workOrderId && s.Status == SerialNumberStatus.Generated)
            .OrderBy(s => s.Serial);
        var serials = count == null ? await query.ToListAsync() : await query.Take(count.Value).ToListAsync();
        var now = SerialNumber.NowUtcMs();
        foreach (var s in serials)
        {
            s.Status = SerialNumberStatus.Verified;
            s.PrintedAt = now;
            s.InspectedAt = now;
        }
        await Context.SaveChangesAsync();
    }

    /// <summary>A second context on the same database, standing in for a concurrent request with its own change tracker.</summary>
    public AppDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options);

    public void Dispose()
    {
        Context.Dispose();
        _connection.Dispose();
    }
}
