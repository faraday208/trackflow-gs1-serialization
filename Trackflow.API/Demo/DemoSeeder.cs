using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.Enums;

namespace Trackflow.API.Demo;

/// <summary>
/// Fills an empty demo database with clearly fictional sample data that looks like a few weeks of use: three invented
/// manufacturers, 14 products and about 40 work orders spread over the last five weeks (finished, on the line, not
/// started, cancelled), with serial numbers, boxes and pallets. The content is in <see cref="DemoPlan"/>.
///
/// The rows are written directly and in batches, not through the printer and camera simulations (their delays would
/// make a nightly reset take minutes); every rule the services enforce is kept instead: a serial number is unique per
/// GTIN, an SSCC is unique and built with the project's own generator, the SSCC counter of each company prefix stands
/// just above the last issued reference, only verified units are aggregated, a box holds at most its capacity, a pallet
/// at most its box capacity. DemoTests proves these on the seeded database and then runs the real services on top of it.
///
/// Deterministic: a fixed pseudo-random seed and a fixed plan give the same data after every reset; only the timestamps
/// move, because they are counted backwards from the clock (<see cref="TimeProvider"/>) at the moment of the reset.
/// All identifiers are valid GS1 numbers (see <see cref="DemoPlan"/> for the company prefixes). The rows that the model
/// seed (AppDbContext.HasData) creates in every database are soft deleted in demo mode, so the lists show only this data.
/// </summary>
public sealed class DemoSeeder
{
    public static string CustomerName => DemoPlan.Makers[0].Name;
    public static string ProductName => DemoPlan.Makers[0].Products[0].Name;
    /// <summary>Lot of the small, finished work order the panel opens with.</summary>
    public static string PackedLot => DemoPlan.Featured.Lot;
    /// <summary>Lot of the fresh work order next to it (nothing printed yet).</summary>
    public static string FreshLot => DemoPlan.Fresh.Lot;
    public const int PackedQuantity = DemoPlan.FeaturedQuantity;
    public const int FreshQuantity = DemoPlan.FreshQuantity;

    /// <summary>The GLNs of the three manufacturers; the first is the one of the featured work order.</summary>
    public static IReadOnlyList<string> Glns { get; } = DemoPlan.Makers.Select(GlnOf).ToList();

    public static string Gln => Glns[0];
    public static string Gtin { get; } = GtinOf(DemoPlan.Makers[0], DemoPlan.Makers[0].Products[0]);

    private const int RandomSeed = 20261221;
    private const int SeedBatchSize = 1000;

    // The rows that the model seed (AppDbContext.HasData) creates in every database; they do not count as data
    private static readonly Guid ModelSeedCustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid[] ModelSeedProductIds = [Guid.Parse("22222222-2222-2222-2222-222222222222"), Guid.Parse("33333333-3333-3333-3333-333333333333")];
    private static readonly Guid ModelSeedWorkOrderId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private readonly ILoggerFactory _loggers;
    private readonly TimeProvider _time;

    public DemoSeeder(ILoggerFactory? loggers = null, TimeProvider? time = null)
    {
        _loggers = loggers ?? NullLoggerFactory.Instance;
        _time = time ?? TimeProvider.System;
    }

    private static string GlnOf(DemoMaker maker)
    {
        var body = maker.CompanyPrefix + "00000"; // 12 digits; the check digit is calculated
        return body + new GS1Service().CalculateGLNCheckDigit(body);
    }

    private static string GtinOf(DemoMaker maker, DemoProduct product)
    {
        var body = "0" + maker.CompanyPrefix + product.ItemReference; // 13 digits; the check digit is calculated
        return body + new GS1Service().CalculateGLNCheckDigit(body);
    }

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
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var clock = new Clock(_time.GetUtcNow().UtcDateTime, new Random(RandomSeed));
        var gs1 = new GS1Service();

        // Thousands of new rows: change detection on every Add would dominate the time, and the rows are all new anyway
        var detectChanges = context.ChangeTracker.AutoDetectChangesEnabled;
        context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

            await RetireModelSeedAsync(context, clock.Now, cancellationToken);

            var products = new Dictionary<(int Maker, int Product), (Guid Id, string Gtin)>();
            var nextSerial = new Dictionary<(int Maker, int Product), int>();
            var nextReference = new Dictionary<string, long>();
            for (var m = 0; m < DemoPlan.Makers.Length; m++)
            {
                var maker = DemoPlan.Makers[m];
                var customer = new Customer
                {
                    Id = Guid.NewGuid(),
                    CompanyName = maker.Name,
                    GLN = GlnOf(maker),
                    Description = maker.Description,
                    CreatedAt = clock.Now.Date.AddDays(-(62 - m * 3)).AddHours(9)
                };
                context.Customers.Add(customer);
                nextReference[maker.CompanyPrefix] = maker.FirstSsccReference;

                for (var p = 0; p < maker.Products.Length; p++)
                {
                    var spec = maker.Products[p];
                    var product = new Product
                    {
                        Id = Guid.NewGuid(),
                        CustomerId = customer.Id,
                        GTIN = GtinOf(maker, spec),
                        Name = spec.Name,
                        CreatedAt = clock.Now.Date.AddDays(-(48 - p * 2 - m)).AddHours(10).AddMinutes(p * 7)
                    };
                    context.Products.Add(product);
                    products[(m, p)] = (product.Id, product.GTIN);
                    nextSerial[(m, p)] = spec.FirstSerial;
                }
            }
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();

            var serialCount = 0;
            foreach (var order in DemoPlan.Orders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (order.Maker, order.Product);
                int start;
                if (order == DemoPlan.Featured)
                    start = DemoPlan.Makers[order.Maker].Products[order.Product].FirstSerial;
                else if (order == DemoPlan.Fresh)
                    start = DemoPlan.FreshSerialStart;
                else
                {
                    start = nextSerial[key];
                    nextSerial[key] = start + order.Quantity;
                }

                var built = BuildOrder(order, products[key].Id, products[key].Gtin, start, clock, gs1, nextReference);
                context.WorkOrders.Add(built.WorkOrder);
                foreach (var chunk in built.Serials.Chunk(SeedBatchSize))
                    context.SerialNumbers.AddRange(chunk);
                context.PackingUnits.AddRange(built.PackingUnits);
                await context.SaveChangesAsync(cancellationToken);
                context.ChangeTracker.Clear();
                serialCount += built.Serials.Count;
            }

            // The counters stand just above the last issued reference, so the next real aggregation cannot collide
            foreach (var (prefix, next) in nextReference)
            {
                var counter = await context.SsccCounters.FirstOrDefaultAsync(c => c.CompanyPrefix == prefix, cancellationToken);
                if (counter is null)
                    context.SsccCounters.Add(new SsccCounter { CompanyPrefix = prefix, NextReference = next });
                else
                {
                    counter.NextReference = Math.Max(counter.NextReference, next);
                    context.Entry(counter).State = EntityState.Modified;
                }
            }
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            logger.LogInformation(
                "Demo data seeded: {Makers} manufacturers, {Orders} work orders, {Serials} serial numbers in {Elapsed:0} ms",
                DemoPlan.Makers.Length, DemoPlan.Orders.Count, serialCount, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        finally
        {
            context.ChangeTracker.AutoDetectChangesEnabled = detectChanges;
        }
    }

    /// <summary>The model seed's sample rows (a company, two products, a work order without serials) would sit among the demo data: soft delete them.</summary>
    private static async Task RetireModelSeedAsync(AppDbContext context, DateTime now, CancellationToken cancellationToken)
    {
        await context.WorkOrders.Where(w => w.Id == ModelSeedWorkOrderId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.IsDeleted, true).SetProperty(w => w.DeletedAt, now), cancellationToken);
        await context.Products.Where(p => ModelSeedProductIds.Contains(p.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeleted, true).SetProperty(p => p.DeletedAt, now), cancellationToken);
        await context.Customers.Where(c => c.Id == ModelSeedCustomerId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true).SetProperty(c => c.DeletedAt, now), cancellationToken);
    }

    private sealed record Built(WorkOrder WorkOrder, List<SerialNumber> Serials, List<PackingUnit> PackingUnits);

    private static Built BuildOrder(
        DemoOrder order, Guid productId, string gtin, int serialStart, Clock clock, GS1Service gs1, Dictionary<string, long> nextReference)
    {
        var maker = DemoPlan.Makers[order.Maker];
        var rng = clock.Random;
        var featured = order == DemoPlan.Featured;

        var months = featured || order == DemoPlan.Fresh ? 24 : rng.Next(18, 37); // 18 to 36 months ahead
        var expiry = WireTime.ToStored(LastDayOfMonth(clock.Now.AddMonths(months)));
        var created = clock.Ms(clock.Cap(clock.Now.Date.AddDays(-order.DaysAgo)
            .AddHours(order.Hour >= 0 ? order.Hour : 5 + rng.Next(16))
            .AddMinutes(order.Hour >= 0 ? order.Minute : rng.Next(60))
            .AddSeconds(rng.Next(60))));

        var workOrder = new WorkOrder
        {
            Id = Guid.NewGuid(),
            ProductId = productId,
            Quantity = order.Quantity,
            LotNumber = order.Lot,
            ExpiryDate = expiry,
            SerialStart = serialStart,
            BoxCapacity = order.BoxCapacity,
            PalletCapacity = order.PalletCapacity,
            Status = WorkOrderStatus.Created,
            CreatedAt = created
        };

        var serials = new List<SerialNumber>(order.Quantity);
        for (var i = 0; i < order.Quantity; i++)
        {
            var serial = (serialStart + i).ToString().PadLeft(10, '0');
            serials.Add(new SerialNumber
            {
                Id = Guid.NewGuid(),
                WorkOrderId = workOrder.Id,
                Serial = serial,
                GS1Barcode = gs1.GenerateGS1Barcode(gtin, serial, expiry, order.Lot),
                Status = SerialNumberStatus.Generated,
                CreatedAt = created
            });
        }

        var units = new List<PackingUnit>();
        // Print, camera and aggregation happen in batches, one timestamp per batch, as the real batch calls do
        var printedAt = clock.Ms(clock.Cap(created.AddMinutes(30 + rng.Next(80)).AddSeconds(rng.Next(60))));
        var inspectedAt = clock.Ms(clock.Cap(printedAt.AddMinutes(8 + rng.Next(18)).AddSeconds(rng.Next(60))));

        switch (order.Scenario)
        {
            case DemoScenario.Created:
                break;

            case DemoScenario.Cancelled:
                workOrder.Status = WorkOrderStatus.Cancelled;
                workOrder.UpdatedAt = clock.Ms(clock.Cap(created.AddHours(2 + rng.Next(18)).AddMinutes(rng.Next(60))));
                break;

            case DemoScenario.Printed:
            {
                var printed = (int)Math.Round(order.Quantity * order.Fraction);
                for (var i = 0; i < printed; i++)
                    Mark(serials[i], SerialNumberStatus.Printed, printedAt, null);
                workOrder.Status = WorkOrderStatus.InProgress;
                workOrder.UpdatedAt = printedAt;
                break;
            }

            default: // Completed, CompletedWithRejects, Verified, PartlyPacked: everything went through the camera
            {
                // The camera rejects a few units; an operator checks most of them by hand later (they become Verified
                // with a later inspection time). The units counted in order.Rejects stay rejected.
                var retried = featured || order.Quantity < 40 ? 0 : rng.Next(0, order.Quantity / 40 + 1);
                var rejected = PickIndices(rng, order.Quantity, order.Rejects + retried);
                var last = inspectedAt;
                foreach (var serial in serials)
                    Mark(serial, SerialNumberStatus.Verified, printedAt, inspectedAt);
                foreach (var i in rejected.Take(order.Rejects))
                    serials[i].Status = SerialNumberStatus.Rejected;
                var retryAt = inspectedAt.AddMinutes(6);
                foreach (var i in rejected.Skip(order.Rejects))
                {
                    retryAt = clock.Ms(clock.Cap(retryAt.AddSeconds(20 + rng.Next(50))));
                    serials[i].InspectedAt = serials[i].UpdatedAt = retryAt;
                    last = retryAt;
                }

                var verified = serials.Where(s => s.Status == SerialNumberStatus.Verified).OrderBy(s => s.Serial).ToList();
                var prefix = maker.CompanyPrefix;
                if (order.Scenario is DemoScenario.Completed or DemoScenario.CompletedWithRejects)
                {
                    var packedAt = clock.Ms(clock.Cap(last.AddMinutes(8 + rng.Next(12)).AddSeconds(rng.Next(60))));
                    var boxCount = (int)Math.Ceiling((double)verified.Count / order.BoxCapacity);
                    var palletCount = (int)Math.Ceiling((double)boxCount / order.PalletCapacity);
                    Pack(workOrder, verified, boxCount, palletCount, prefix, nextReference, packedAt, _ => packedAt, units);
                    workOrder.Status = WorkOrderStatus.Completed;
                    workOrder.UpdatedAt = packedAt;
                }
                else if (order.Scenario == DemoScenario.PartlyPacked)
                {
                    var boxCount = (int)(verified.Count * order.Fraction) / order.BoxCapacity;
                    var palletCount = boxCount / order.PalletCapacity; // only full pallets; the other boxes stay loose
                    var packedAt = clock.Ms(clock.Cap(last.AddMinutes(8 + rng.Next(12))));
                    Pack(workOrder, verified, boxCount, palletCount, prefix, nextReference, packedAt,
                        box => clock.Ms(clock.Cap(packedAt.AddMinutes(box * 3).AddSeconds(rng.Next(60)))), units);
                    workOrder.Status = WorkOrderStatus.InProgress;
                    workOrder.UpdatedAt = units.Count > 0 ? units.Max(u => u.CreatedAt) : last;
                }
                else
                {
                    workOrder.Status = WorkOrderStatus.InProgress;
                    workOrder.UpdatedAt = last;
                }
                break;
            }
        }

        return new Built(workOrder, serials, units);
    }

    private static void Mark(SerialNumber serial, SerialNumberStatus status, DateTime printedAt, DateTime? inspectedAt)
    {
        serial.Status = status;
        serial.PrintedAt = printedAt;
        serial.InspectedAt = inspectedAt;
        serial.UpdatedAt = inspectedAt ?? printedAt;
    }

    /// <summary>
    /// Boxes and pallets the way AggregationService builds them: serials by serial number into boxes of the box capacity,
    /// boxes in order onto pallets of the pallet capacity, SSCCs from one run of the company prefix's counter (boxes first,
    /// then pallets). A box beyond the last pallet stays loose. <paramref name="boxTime"/> gives each box its creation time.
    /// </summary>
    private static void Pack(
        WorkOrder workOrder, List<SerialNumber> serials, int boxCount, int palletCount, string companyPrefix,
        Dictionary<string, long> nextReference, DateTime palletTime, Func<int, DateTime> boxTime, List<PackingUnit> units)
    {
        var generator = new SSCCGenerator(companyPrefix, checked((int)nextReference[companyPrefix]));
        var boxes = new List<PackingUnit>();
        for (var i = 0; i < boxCount; i++)
        {
            var at = boxTime(i);
            var box = new PackingUnit
            {
                Id = Guid.NewGuid(),
                WorkOrderId = workOrder.Id,
                Type = PackingUnitType.Box,
                SSCC = generator.GenerateSSCC(),
                CreatedAt = at
            };
            boxes.Add(box);
            foreach (var serial in serials.Skip(i * workOrder.BoxCapacity).Take(workOrder.BoxCapacity))
            {
                serial.PackingUnitId = box.Id;
                serial.Status = SerialNumberStatus.Aggregated;
                serial.UpdatedAt = at;
            }
        }

        var pallets = new List<PackingUnit>();
        for (var i = 0; i < palletCount; i++)
        {
            var pallet = new PackingUnit
            {
                Id = Guid.NewGuid(),
                WorkOrderId = workOrder.Id,
                Type = PackingUnitType.Pallet,
                SSCC = generator.GenerateSSCC(),
                CreatedAt = palletTime
            };
            pallets.Add(pallet);
            foreach (var box in boxes.Skip(i * workOrder.PalletCapacity).Take(workOrder.PalletCapacity))
                box.ParentId = pallet.Id;
        }

        nextReference[companyPrefix] += boxCount + palletCount;
        units.AddRange(pallets);
        units.AddRange(boxes);
    }

    /// <summary><paramref name="count"/> distinct indices below <paramref name="n"/>, in random order.</summary>
    private static List<int> PickIndices(Random rng, int n, int count)
    {
        var take = Math.Min(count, n);
        var indices = Enumerable.Range(0, n).ToArray();
        for (var i = 0; i < take; i++)
        {
            var j = rng.Next(i, n);
            (indices[i], indices[j]) = (indices[j], indices[i]);
        }
        return indices.Take(take).ToList();
    }

    private static DateOnly LastDayOfMonth(DateTime date) =>
        new DateOnly(date.Year, date.Month, 1).AddMonths(1).AddDays(-1);

    /// <summary>The moment of the reset and the one pseudo-random sequence; nothing in the history lies after the reset.</summary>
    private sealed class Clock(DateTime now, Random random)
    {
        private readonly DateTime _latest = now.AddMinutes(-2);

        public DateTime Now { get; } = DateTime.SpecifyKind(now, DateTimeKind.Utc);
        public Random Random { get; } = random;

        public DateTime Cap(DateTime value) => value > _latest ? _latest : value;

        /// <summary>Whole milliseconds, the precision the API exports step times with.</summary>
        public DateTime Ms(DateTime value) => new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}
