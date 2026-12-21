using Microsoft.EntityFrameworkCore;
using Trackflow.Application.Exceptions;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// The PLC keeps its run state in a static dictionary shared by every instance in the process, so each test uses
/// work orders it created itself (fresh ids); the seeded work order is never started here.
/// </summary>
public class PLCServiceTests
{
    private static async Task<WorkOrderStatus> WorkOrderStatusAsync(TestDb db, Guid id) =>
        await db.Context.WorkOrders.AsNoTracking().Where(w => w.Id == id).Select(w => w.Status).SingleAsync();

    // --- Start ---

    [Fact]
    public async Task Start_UnknownWorkOrder_Throws()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().StartProductionAsync(Guid.NewGuid()));
        Assert.Equal("Work order not found", ex.Message);
    }

    [Fact]
    public async Task Start_SetsRunningState_AndMovesWorkOrderToInProgress()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var before = DateTime.UtcNow;

        var status = await db.Plc().StartProductionAsync(wo.Id);

        Assert.Equal(wo.Id, status.WorkOrderId);
        Assert.True(status.IsRunning);
        Assert.NotNull(status.StartedAt);
        Assert.True(status.StartedAt >= before);
        Assert.Null(status.StoppedAt);
        Assert.Equal("Production line started", status.Message);
        Assert.Equal(WorkOrderStatus.InProgress, await WorkOrderStatusAsync(db, wo.Id));
    }

    [Fact]
    public async Task Start_WhileRunning_ReturnsTheSameRun_WithoutRestarting()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var first = await db.Plc().StartProductionAsync(wo.Id);

        var second = await db.Plc().StartProductionAsync(wo.Id);

        Assert.True(second.IsRunning);
        Assert.Equal(first.StartedAt, second.StartedAt);
        Assert.Equal("Production line started", second.Message);
    }

    [Fact]
    public async Task Start_StateIsSharedAcrossServiceInstances()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var first = await db.Plc().StartProductionAsync(wo.Id);

        var viaOtherInstance = await db.Plc().GetStatusAsync(wo.Id);

        Assert.True(viaOtherInstance.IsRunning);
        Assert.Equal(first.StartedAt, viaOtherInstance.StartedAt);
    }

    [Fact]
    public async Task Start_AfterWorkOrderWasSoftDeleted_Throws()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        Assert.True(await db.WorkOrders.DeleteAsync(wo.Id));

        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().StartProductionAsync(wo.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().GetStatusAsync(wo.Id));
    }

    // --- Stop ---

    [Fact]
    public async Task Stop_UnknownWorkOrder_Throws()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().StopProductionAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Stop_RunningLine_RecordsStopTime()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var started = await db.Plc().StartProductionAsync(wo.Id);

        var stopped = await db.Plc().StopProductionAsync(wo.Id);

        Assert.False(stopped.IsRunning);
        Assert.Equal(started.StartedAt, stopped.StartedAt);
        Assert.NotNull(stopped.StoppedAt);
        Assert.True(stopped.StoppedAt >= stopped.StartedAt);
        Assert.Equal("Production line stopped", stopped.Message);
        Assert.False((await db.Plc().GetStatusAsync(wo.Id)).IsRunning);
    }

    [Fact]
    public async Task Stop_NeverStartedOrAlreadyStopped_ReportsAlreadyStopped()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);

        var neverStarted = await db.Plc().StopProductionAsync(wo.Id);
        Assert.False(neverStarted.IsRunning);
        Assert.Equal("Production is already stopped", neverStarted.Message);
        Assert.Equal(wo.Id, neverStarted.WorkOrderId);

        await db.Plc().StartProductionAsync(wo.Id);
        await db.Plc().StopProductionAsync(wo.Id);
        var again = await db.Plc().StopProductionAsync(wo.Id);
        Assert.False(again.IsRunning);
        Assert.Equal("Production is already stopped", again.Message);
    }

    [Fact]
    public async Task Start_AfterStop_BeginsANewRun()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        await db.Plc().StartProductionAsync(wo.Id);
        await db.Plc().StopProductionAsync(wo.Id);
        await Task.Delay(5);

        var restarted = await db.Plc().StartProductionAsync(wo.Id);

        Assert.True(restarted.IsRunning);
        Assert.Null(restarted.StoppedAt);
        Assert.Equal("Production line started", restarted.Message);
    }

    // --- Status ---

    [Fact]
    public async Task GetStatus_BeforeAnyStart_SaysNotStarted()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);

        var status = await db.Plc().GetStatusAsync(wo.Id);

        Assert.Equal(wo.Id, status.WorkOrderId);
        Assert.False(status.IsRunning);
        Assert.Null(status.StartedAt);
        Assert.Equal("Production has not been started", status.Message);
    }

    [Fact]
    public async Task GetStatus_UnknownOrDeletedWorkOrder_ThrowsNotFound_ExistingOneIsNotRunning()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);

        var status = await db.Plc().GetStatusAsync(wo.Id);
        Assert.Equal(wo.Id, status.WorkOrderId);
        Assert.False(status.IsRunning);

        await db.WorkOrders.DeleteAsync(wo.Id);
        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().GetStatusAsync(wo.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().GetStatusAsync(Guid.NewGuid()));
    }

    // --- Pallet complete ---

    [Fact]
    public async Task PalletComplete_UnknownPallet_ThrowsNotFound()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().PalletCompleteSignalAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task PalletComplete_Pallet_ReturnsTrue_ButABoxIsNotFound()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4, boxCapacity: 2, palletCapacity: 2);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var units = await db.Context.PackingUnits.Where(p => p.WorkOrderId == wo.Id).ToListAsync();
        var pallet = units.Single(u => u.Type == PackingUnitType.Pallet);
        var box = units.First(u => u.Type == PackingUnitType.Box);

        Assert.True(await db.Plc().PalletCompleteSignalAsync(pallet.Id));
        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().PalletCompleteSignalAsync(box.Id));
    }

    [Fact]
    public async Task PalletComplete_AfterTheWorkOrderWasReset_PalletIsGone()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(2, boxCapacity: 2, palletCapacity: 1);
        await db.VerifyAsync(wo.Id);
        await db.Aggregation.AggregateWorkOrderAsync(wo.Id);
        var pallet = await db.Context.PackingUnits.SingleAsync(p => p.WorkOrderId == wo.Id && p.Type == PackingUnitType.Pallet);
        Assert.True(await db.WorkOrders.ResetWorkOrderAsync(wo.Id));

        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().PalletCompleteSignalAsync(pallet.Id));
    }

    // --- Production statistics ---

    [Fact]
    public async Task ProductionStatus_UnknownOrDeletedWorkOrder_Throws()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        await db.WorkOrders.DeleteAsync(wo.Id);

        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().GetProductionStatusAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<NotFoundException>(() => db.Plc().GetProductionStatusAsync(wo.Id));
    }

    [Fact]
    public async Task ProductionStatus_FreshWorkOrder_HasEverythingGenerated_AndIsNotRunning()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(7);

        var status = await db.Plc().GetProductionStatusAsync(wo.Id);

        Assert.Equal(wo.Id, status.WorkOrderId);
        Assert.Equal(7, status.TotalSerials);
        Assert.Equal(7, status.Generated);
        Assert.Equal(0, status.Printed + status.Verified + status.Rejected + status.Aggregated);
        Assert.False(status.IsRunning);
    }

    [Fact]
    public async Task ProductionStatus_CountsEachStatus_AndFollowsTheRunState()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(10);
        var plan = new[]
        {
            SerialNumberStatus.Printed, SerialNumberStatus.Printed,
            SerialNumberStatus.Verified, SerialNumberStatus.Verified, SerialNumberStatus.Verified,
            SerialNumberStatus.Rejected,
            SerialNumberStatus.Aggregated, SerialNumberStatus.Aggregated
        };
        for (var i = 0; i < plan.Length; i++)
            await db.SetStatusAsync(wo.Id, i, plan[i]);

        var idle = await db.Plc().GetProductionStatusAsync(wo.Id);
        Assert.Equal(10, idle.TotalSerials);
        Assert.Equal(2, idle.Generated);
        Assert.Equal(2, idle.Printed);
        Assert.Equal(3, idle.Verified);
        Assert.Equal(1, idle.Rejected);
        Assert.Equal(2, idle.Aggregated);
        Assert.False(idle.IsRunning);

        await db.Plc().StartProductionAsync(wo.Id);
        Assert.True((await db.Plc().GetProductionStatusAsync(wo.Id)).IsRunning);
        await db.Plc().StopProductionAsync(wo.Id);
        Assert.False((await db.Plc().GetProductionStatusAsync(wo.Id)).IsRunning);
    }

    // --- Start on a finished work order ---

    [Theory]
    [InlineData(WorkOrderStatus.Completed)]
    [InlineData(WorkOrderStatus.Cancelled)]
    public async Task Start_OnFinishedWorkOrder_Throws_AndLeavesStatusAndPlcStateUntouched(WorkOrderStatus finished)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        Assert.True(await db.WorkOrders.UpdateStatusAsync(wo.Id, finished));

        var ex = await Assert.ThrowsAsync<ConflictException>(() => db.Plc().StartProductionAsync(wo.Id));

        Assert.Contains(finished.ToString(), ex.Message);
        Assert.Equal(finished, await WorkOrderStatusAsync(db, wo.Id));
        Assert.False((await db.Plc().GetStatusAsync(wo.Id)).IsRunning);
    }

    [Fact]
    public async Task Start_OnCreatedAndInProgressWorkOrder_StillWorks()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        Assert.True(await db.WorkOrders.UpdateStatusAsync(wo.Id, WorkOrderStatus.InProgress));

        var status = await db.Plc().StartProductionAsync(wo.Id);

        Assert.True(status.IsRunning);
        Assert.Equal(WorkOrderStatus.InProgress, await WorkOrderStatusAsync(db, wo.Id));
    }
}
