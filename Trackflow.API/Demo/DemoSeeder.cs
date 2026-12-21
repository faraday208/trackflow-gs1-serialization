using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.API.Demo;

/// <summary>
/// Fills an empty demo database with a small, clearly fictional sample set, entirely through the application's own
/// services (so every rule, check digit and SSCC allocation is the real one): one customer, one product, one work order
/// that has been printed, verified and aggregated (labels, DataMatrix and the EPCIS export have something to show) and
/// one fresh work order for visitors to run themselves.
///
/// The identifiers are valid GS1 numbers built with the project's own check digit code, on the company prefix
/// 0614141, the example prefix of the GS1 General Specifications, so they cannot belong to a real company.
/// </summary>
public sealed class DemoSeeder
{
    public const string CustomerName = "Example Pharma Ltd. (fictional demo company)";
    public const string ProductName = "Example Tablets 20 mg (fictional)";
    public const string PackedLot = "DEMO-LOT-1";
    public const string FreshLot = "DEMO-LOT-2";
    public const int PackedQuantity = 25;
    public const int FreshQuantity = 20;

    private const string GlnBody = "061414100000";   // 12 digits; the check digit is calculated
    private const string GtinBody = "0061414112345"; // 13 digits; the check digit is calculated
    private const int MaxLineRounds = 20;

    // The customer that the model seed (AppDbContext.HasData) creates in every database; it does not count as data
    private static readonly Guid ModelSeedCustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly ILoggerFactory _loggers;

    public DemoSeeder(ILoggerFactory? loggers = null)
    {
        _loggers = loggers ?? NullLoggerFactory.Instance;
    }

    public static string Gln { get; } = GlnBody + new GS1Service().CalculateGLNCheckDigit(GlnBody);
    public static string Gtin { get; } = GtinBody + new GS1Service().CalculateGLNCheckDigit(GtinBody);

    /// <summary>"Empty" means: no customer besides the one the model seed creates, deleted customers included.</summary>
    public static async Task<bool> IsEmptyAsync(AppDbContext context, CancellationToken cancellationToken = default) =>
        !await context.Customers.IgnoreQueryFilters()
            .AnyAsync(c => c.Id != ModelSeedCustomerId, cancellationToken);

    /// <summary>Seeds when <see cref="IsEmptyAsync"/>; returns whether it did.</summary>
    public async Task<bool> SeedIfEmptyAsync(AppDbContext context, CancellationToken cancellationToken = default)
    {
        if (!await IsEmptyAsync(context, cancellationToken))
            return false;

        await SeedAsync(context, cancellationToken);
        return true;
    }

    private async Task SeedAsync(AppDbContext context, CancellationToken cancellationToken)
    {
        var logger = _loggers.CreateLogger<DemoSeeder>();
        var gs1 = new GS1Service();
        var customers = new CustomerService(context, gs1);
        var products = new ProductService(context, gs1);
        var workOrders = new WorkOrderService(context, gs1); // no limits: the seed must never be refused by the demo caps
        var printer = new PrinterService(context, _loggers.CreateLogger<PrinterService>());
        var camera = new CameraService(context, _loggers.CreateLogger<CameraService>());
        var aggregation = new AggregationService(context);

        var customer = await customers.CreateAsync(new CreateCustomerDto
        {
            CompanyName = CustomerName,
            GLN = Gln,
            Description = "Sample data of the public demo. Not a real company."
        });
        var product = await products.CreateAsync(new CreateProductDto
        {
            CustomerId = customer.Id,
            GTIN = Gtin,
            Name = ProductName
        });

        var expiry = LastDayOfMonth(DateTime.UtcNow.AddYears(2));
        var packed = await workOrders.CreateAsync(new CreateWorkOrderDto
        {
            ProductId = product.Id,
            Quantity = PackedQuantity,
            LotNumber = PackedLot,
            ExpiryDate = expiry,
            SerialStart = 1,
            BoxCapacity = 10,
            PalletCapacity = 2
        });

        // The printer and camera simulations fail a few percent of the units at random: repeat until every unit is
        // verified (a rejected unit is re-checked manually, as an operator would)
        for (var round = 0; round < MaxLineRounds && !cancellationToken.IsCancellationRequested; round++)
        {
            var open = await context.SerialNumbers.AsNoTracking()
                .Where(s => s.WorkOrderId == packed.Id && s.Status != SerialNumberStatus.Verified)
                .Select(s => new { s.Id, s.Status })
                .ToListAsync(cancellationToken);
            if (open.Count == 0)
                break;

            if (open.Any(s => s.Status == SerialNumberStatus.Generated))
                await printer.PrintBatchAsync(packed.Id);
            if (open.Any(s => s.Status is SerialNumberStatus.Generated or SerialNumberStatus.Printed))
                await camera.VerifyBatchAsync(packed.Id);
            foreach (var rejected in open.Where(s => s.Status == SerialNumberStatus.Rejected))
                await camera.RetryVerifyAsync(rejected.Id);
            context.ChangeTracker.Clear();
        }

        cancellationToken.ThrowIfCancellationRequested();
        await aggregation.AggregateWorkOrderAsync(packed.Id);

        await workOrders.CreateAsync(new CreateWorkOrderDto
        {
            ProductId = product.Id,
            Quantity = FreshQuantity,
            LotNumber = FreshLot,
            ExpiryDate = expiry,
            SerialStart = 101,
            BoxCapacity = 5,
            PalletCapacity = 2
        });

        logger.LogInformation(
            "Demo data seeded: customer GLN {Gln}, product GTIN {Gtin}, work order {WorkOrderId} packed, one fresh work order",
            Gln, Gtin, packed.Id);
    }

    private static DateTime LastDayOfMonth(DateTime date) =>
        new DateTime(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1).AddDays(-1);
}
