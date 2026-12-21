using Microsoft.EntityFrameworkCore;
using Trackflow.Domain.Entities;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// PrintedAt and InspectedAt feed the EPCIS export. The printer and camera fail at random, so the assertions hold for
/// every outcome: a batch shares one timestamp, a step stamps only its own field, and every move back clears them.
/// </summary>
public class StepTimestampTests
{
    private static Task<List<SerialNumber>> ReadAsync(TestDb db, Guid workOrderId)
    {
        db.Context.ChangeTracker.Clear();
        return db.SerialsAsync(workOrderId);
    }

    [Fact]
    public void NowUtcMs_IsUtcWithWholeMilliseconds()
    {
        var now = SerialNumber.NowUtcMs();

        Assert.Equal(DateTimeKind.Utc, now.Kind);
        Assert.Equal(0, now.Ticks % TimeSpan.TicksPerMillisecond);
    }

    [Fact]
    public async Task PrintBatch_StampsEveryPrintedSerialWithOneSharedTime_AndNothingElse()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(12);
        var before = SerialNumber.NowUtcMs();

        var result = await db.Printer().PrintBatchAsync(wo.Id);

        var serials = await ReadAsync(db, wo.Id);
        var printed = serials.Where(s => s.Status == SerialNumberStatus.Printed).ToList();
        Assert.Equal(result.Printed, printed.Count);
        Assert.All(serials, s => Assert.Null(s.InspectedAt));
        Assert.All(serials.Where(s => s.Status == SerialNumberStatus.Generated), s => Assert.Null(s.PrintedAt));
        Assert.All(printed, s => Assert.NotNull(s.PrintedAt));
        Assert.True(printed.Select(s => s.PrintedAt).Distinct().Count() <= 1, "one batch, one timestamp");
        if (printed.Count > 0)
        {
            Assert.True(printed[0].PrintedAt >= before);
            Assert.Equal(0, printed[0].PrintedAt!.Value.Ticks % TimeSpan.TicksPerMillisecond);
        }
    }

    [Fact]
    public async Task Print_SingleSerial_UsesTheGivenTime()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var id = (await db.SerialsAsync(wo.Id)).Single().Id;
        var stamp = new DateTime(2026, 12, 1, 8, 30, 0, 123, DateTimeKind.Utc);

        // The simulated printer fails 2% of the jobs: repeat until it prints
        for (var i = 0; i < 50 && (await db.Printer().PrintAsync(id, stamp)).Success == false; i++) { }

        var serial = (await ReadAsync(db, wo.Id)).Single();
        Assert.Equal(SerialNumberStatus.Printed, serial.Status);
        Assert.Equal(stamp, serial.PrintedAt);
    }

    [Fact]
    public async Task Print_RefusedSerial_KeepsItsTimestamps()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Verified);

        await db.Printer().PrintAsync(serial.Id);

        Assert.Null((await ReadAsync(db, wo.Id)).Single().PrintedAt);
    }

    [Fact]
    public async Task VerifyBatch_StampsVerifiedAndRejectedSerialsWithOneSharedTime_AndKeepsPrintedAt()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(12);
        var printTime = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        foreach (var s in await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).ToListAsync())
        {
            s.Status = SerialNumberStatus.Printed;
            s.PrintedAt = printTime;
        }
        // A malformed barcode is rejected deterministically; the rest passes or fails at random
        (await db.Context.SerialNumbers.FirstAsync(s => s.WorkOrderId == wo.Id)).GS1Barcode = "broken";
        await db.Context.SaveChangesAsync();
        var before = SerialNumber.NowUtcMs();

        await db.Camera().VerifyBatchAsync(wo.Id);

        var serials = await ReadAsync(db, wo.Id);
        Assert.All(serials, s => Assert.Contains(s.Status, new[] { SerialNumberStatus.Verified, SerialNumberStatus.Rejected }));
        Assert.All(serials, s => Assert.Equal(printTime, s.PrintedAt));
        Assert.Single(serials.Select(s => s.InspectedAt).Distinct());
        Assert.True(serials[0].InspectedAt >= before);
        Assert.Equal(SerialNumberStatus.Rejected, serials.Single(s => s.GS1Barcode == "broken").Status);
    }

    [Fact]
    public async Task Verify_SingleRejectedSerial_IsStamped_AndGivenTimeWins()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Printed);
        serial.GS1Barcode = "broken";
        await db.Context.SaveChangesAsync();
        var stamp = new DateTime(2026, 12, 1, 9, 0, 0, 5, DateTimeKind.Utc);

        await db.Camera().VerifyAsync(serial.Id, stamp);

        var read = (await ReadAsync(db, wo.Id)).Single();
        Assert.Equal(SerialNumberStatus.Rejected, read.Status);
        Assert.Equal(stamp, read.InspectedAt);
    }

    [Fact]
    public async Task Verify_SingleSerial_StampsEitherOutcome()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(20);
        foreach (var s in await db.Context.SerialNumbers.Where(s => s.WorkOrderId == wo.Id).ToListAsync())
            s.Status = SerialNumberStatus.Printed;
        await db.Context.SaveChangesAsync();
        var ids = (await db.SerialsAsync(wo.Id)).Select(s => s.Id).ToList();

        foreach (var id in ids)
            await db.Camera().VerifyAsync(id); // random: verified (95%) or rejected by a simulated read error

        var serials = await ReadAsync(db, wo.Id);
        Assert.All(serials, s => Assert.NotNull(s.InspectedAt));
    }

    [Fact]
    public async Task Verify_RefusedSerial_IsNotStamped()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);

        var serial = (await db.SerialsAsync(wo.Id)).Single(); // still Generated
        await db.Camera().VerifyAsync(serial.Id);

        Assert.Null((await ReadAsync(db, wo.Id)).Single().InspectedAt);
    }

    [Fact]
    public async Task RetryVerify_MovesTheInspectionTimeToTheManualCheck()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Rejected);
        var old = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        serial.InspectedAt = old;
        await db.Context.SaveChangesAsync();

        var result = await db.Camera().RetryVerifyAsync(serial.Id);

        Assert.True(result.Success);
        var read = (await ReadAsync(db, wo.Id)).Single();
        Assert.Equal(SerialNumberStatus.Verified, read.Status);
        Assert.True(read.InspectedAt > old);
    }

    [Fact]
    public async Task Reset_ClearsBothTimestamps()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(15);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        Assert.All(await ReadAsync(db, wo.Id), s => { Assert.NotNull(s.PrintedAt); Assert.NotNull(s.InspectedAt); });

        Assert.True(await db.WorkOrders.ResetWorkOrderAsync(wo.Id));

        Assert.All(await ReadAsync(db, wo.Id), s =>
        {
            Assert.Equal(SerialNumberStatus.Generated, s.Status);
            Assert.Null(s.PrintedAt);
            Assert.Null(s.InspectedAt);
            Assert.Null(s.PackingUnitId);
        });
    }

    [Fact]
    public async Task Reaggregation_ClearsTimestampsOfTheSerialsItSendsBackToGenerated_AndOnlyThose()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(6, boxCapacity: 3);
        await db.VerifyAsync(wo.Id);
        var all = await db.SerialsAsync(wo.Id);
        await db.Aggregation.CreateBoxAsync(wo.Id, all.Take(3).Select(s => s.Id).ToList()); // three aggregated, three still verified

        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);

        var serials = await ReadAsync(db, wo.Id);
        var reset = serials.Where(s => s.Status == SerialNumberStatus.Generated).ToList();
        var aggregated = serials.Where(s => s.Status == SerialNumberStatus.Aggregated).ToList();
        Assert.Equal(3, reset.Count);
        Assert.Equal(3, aggregated.Count);
        Assert.All(reset, s => { Assert.Null(s.PrintedAt); Assert.Null(s.InspectedAt); });
        Assert.All(aggregated, s => { Assert.NotNull(s.PrintedAt); Assert.NotNull(s.InspectedAt); });
    }
}
