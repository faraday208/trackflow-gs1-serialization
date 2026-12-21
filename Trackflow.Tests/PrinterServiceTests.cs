using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// The printer fails a share of its jobs at random (not injectable), so these tests assert what holds for every outcome:
/// a successful print moves the serial to Printed, a failed one leaves it Generated, and the counts add up.
/// </summary>
public class PrinterServiceTests
{
    [Fact]
    public async Task Print_UnknownSerial_ReportsNotFound()
    {
        using var db = new TestDb();
        var id = Guid.NewGuid();

        var result = await db.Printer().PrintAsync(id);

        Assert.False(result.Success);
        Assert.Equal(id, result.SerialNumberId);
        Assert.Equal("Serial number not found", result.Message);
    }

    [Theory]
    [InlineData(SerialNumberStatus.Printed)]
    [InlineData(SerialNumberStatus.Verified)]
    [InlineData(SerialNumberStatus.Rejected)]
    [InlineData(SerialNumberStatus.Aggregated)]
    public async Task Print_SerialNotInGeneratedStatus_IsRefusedAndUnchanged(SerialNumberStatus status)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, status);

        var result = await db.Printer().PrintAsync(serial.Id);

        Assert.False(result.Success);
        Assert.Contains($"current status: {status}", result.Message);
        Assert.Equal(status, await db.StatusOfAsync(serial.Id));
    }

    [Fact]
    public async Task Print_GeneratedSerial_OutcomeMatchesPersistedStatus()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(10);
        var ids = (await db.SerialsAsync(wo.Id)).Select(s => s.Id).ToList();
        var printer = db.Printer();

        foreach (var id in ids)
        {
            var before = DateTime.UtcNow;
            var result = await printer.PrintAsync(id);

            Assert.Equal(id, result.SerialNumberId);
            Assert.True(result.PrintedAt >= before);
            if (result.Success)
            {
                Assert.Equal("Print successful", result.Message);
                Assert.Equal(SerialNumberStatus.Printed, await db.StatusOfAsync(id));
            }
            else
            {
                Assert.Equal("Printer error (simulated)", result.Message);
                Assert.Equal(SerialNumberStatus.Generated, await db.StatusOfAsync(id));
            }
        }
    }

    [Fact]
    public async Task Print_FailedSerialCanBePrintedAgain_SoRepeatedJobsConverge()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var id = (await db.SerialsAsync(wo.Id)).Single().Id;

        // Each attempt fails with probability 0.02; 60 attempts leave no realistic chance of never printing
        var success = false;
        for (var i = 0; i < 60 && !success; i++)
            success = (await db.Printer().PrintAsync(id)).Success;

        Assert.True(success);
        Assert.Equal(SerialNumberStatus.Printed, await db.StatusOfAsync(id));
        // Once printed, the same serial is refused
        var again = await db.Printer().PrintAsync(id);
        Assert.False(again.Success);
        Assert.Contains("Printed", again.Message);
    }

    [Fact]
    public async Task PrintBatch_UnknownWorkOrder_Throws()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<NotFoundException>(() => db.Printer().PrintBatchAsync(Guid.NewGuid()));
        Assert.Equal("Work order not found", ex.Message);
    }

    [Fact]
    public async Task PrintBatch_WorkOrderWithoutSerials_ReturnsEmptyResult()
    {
        using var db = new TestDb();
        var seeded = Guid.Parse("44444444-4444-4444-4444-444444444444");

        var result = await db.Printer().PrintBatchAsync(seeded);

        Assert.Equal(0, result.Total);
        Assert.Equal(0, result.Printed);
        Assert.Equal(0, result.Failed);
        Assert.Empty(result.Details);
    }

    [Fact]
    public async Task PrintBatch_PrintsAllGeneratedSerialsInSerialOrder_AndCountsAddUp()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(12, serialStart: 500);
        var serials = await db.SerialsAsync(wo.Id);

        var result = await db.Printer().PrintBatchAsync(wo.Id);

        Assert.Equal(12, result.Total);
        Assert.Equal(12, result.Details.Count);
        Assert.Equal(result.Total, result.Printed + result.Failed);
        Assert.Equal(serials.Select(s => s.Id), result.Details.Select(d => d.SerialNumberId));
        Assert.Equal(result.Printed, result.Details.Count(d => d.Success));

        var counts = await db.StatusCountsAsync(wo.Id);
        Assert.Equal(result.Printed, counts.GetValueOrDefault(SerialNumberStatus.Printed));
        Assert.Equal(result.Failed, counts.GetValueOrDefault(SerialNumberStatus.Generated));
        Assert.Equal(12, counts.Values.Sum()); // nothing else than Printed or Generated was produced
    }

    [Fact]
    public async Task PrintBatch_RepeatedUntilNothingIsLeft_PrintsEverySerialExactlyOnce()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(8);
        var printed = 0;

        for (var round = 0; round < 30; round++)
        {
            var r = await db.Printer().PrintBatchAsync(wo.Id);
            if (r.Total == 0)
                break;
            // Only the serials still in Generated status are attempted again
            printed += r.Printed;
        }

        Assert.Equal(8, printed);
        var counts = await db.StatusCountsAsync(wo.Id);
        Assert.Equal(new Dictionary<SerialNumberStatus, int> { [SerialNumberStatus.Printed] = 8 }, counts);
    }

    [Fact]
    public async Task PrintBatch_WithCount_PrintsOnlyTheFirstSerialsInOrder()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(6);
        var serials = await db.SerialsAsync(wo.Id);

        var result = await db.Printer().PrintBatchAsync(wo.Id, 3);

        Assert.Equal(3, result.Total);
        Assert.Equal(serials.Take(3).Select(s => s.Id), result.Details.Select(d => d.SerialNumberId));
        var after = await db.SerialsAsync(wo.Id);
        Assert.All(after.Skip(3), s => Assert.Equal(SerialNumberStatus.Generated, s.Status));
    }

    [Fact]
    public async Task PrintBatch_CountLargerThanAvailable_PrintsWhatExists()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(2);

        var result = await db.Printer().PrintBatchAsync(wo.Id, 50);

        Assert.Equal(2, result.Total);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-4)]
    public async Task PrintBatch_NonPositiveCount_MeansAllSerials(int count)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(3);

        var result = await db.Printer().PrintBatchAsync(wo.Id, count);

        Assert.Equal(3, result.Total);
    }

    [Fact]
    public async Task PrintBatch_SkipsSerialsThatAreNotGenerated()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(5);
        var verified = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Verified);
        var rejected = await db.SetStatusAsync(wo.Id, 1, SerialNumberStatus.Rejected);

        var result = await db.Printer().PrintBatchAsync(wo.Id);

        Assert.Equal(3, result.Total);
        Assert.DoesNotContain(result.Details, d => d.SerialNumberId == verified.Id || d.SerialNumberId == rejected.Id);
        Assert.Equal(SerialNumberStatus.Verified, await db.StatusOfAsync(verified.Id));
        Assert.Equal(SerialNumberStatus.Rejected, await db.StatusOfAsync(rejected.Id));
    }

    [Fact]
    public async Task Print_AfterWorkOrderWasSoftDeleted_SerialIsNotFound_AndBatchThrows()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(2);
        var serialId = (await db.SerialsAsync(wo.Id)).First().Id;
        Assert.True(await db.WorkOrders.DeleteAsync(wo.Id));

        var single = await db.Printer().PrintAsync(serialId);
        await Assert.ThrowsAsync<NotFoundException>(() => db.Printer().PrintBatchAsync(wo.Id));

        Assert.False(single.Success);
        Assert.Equal("Serial number not found", single.Message);
        var row = await db.Context.SerialNumbers.IgnoreQueryFilters().SingleAsync(s => s.Id == serialId);
        Assert.Equal(SerialNumberStatus.Generated, row.Status);
    }
}
