using Microsoft.EntityFrameworkCore;
using Trackflow.Shared.Enums;

namespace Trackflow.Tests;

/// <summary>
/// The camera rejects a share of valid units at random (not injectable). Deterministic paths use the GS1 format check
/// (a tampered barcode is always rejected) and manual retry; the random path is covered by invariants that hold for every outcome.
/// </summary>
public class CameraServiceTests
{
    private static async Task<Guid> PrintedSerialAsync(TestDb db, Guid workOrderId, int index = 0)
    {
        var serial = await db.SetStatusAsync(workOrderId, index, SerialNumberStatus.Printed);
        return serial.Id;
    }

    private static async Task SetBarcodeAsync(TestDb db, Guid serialId, string barcode)
    {
        var row = await db.Context.SerialNumbers.SingleAsync(s => s.Id == serialId);
        row.GS1Barcode = barcode;
        await db.Context.SaveChangesAsync();
    }

    // --- Verify (single) ---

    [Fact]
    public async Task Verify_UnknownSerial_ReportsNotFound()
    {
        using var db = new TestDb();
        var id = Guid.NewGuid();

        var result = await db.Camera().VerifyAsync(id);

        Assert.False(result.Success);
        Assert.Equal(id, result.SerialNumberId);
        Assert.Equal("Serial number not found", result.Message);
        Assert.Equal(string.Empty, result.ExpectedBarcode);
    }

    [Theory]
    [InlineData(SerialNumberStatus.Generated)]
    [InlineData(SerialNumberStatus.Verified)]
    [InlineData(SerialNumberStatus.Rejected)]
    [InlineData(SerialNumberStatus.Aggregated)]
    public async Task Verify_SerialNotPrinted_IsRefusedWithExpectedBarcode_AndUnchanged(SerialNumberStatus status)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, status);

        var result = await db.Camera().VerifyAsync(serial.Id);

        Assert.False(result.Success);
        Assert.Contains($"current status: {status}", result.Message);
        Assert.Equal(serial.GS1Barcode, result.ExpectedBarcode);
        Assert.Equal(string.Empty, result.ScannedBarcode);
        Assert.Equal(status, await db.StatusOfAsync(serial.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a barcode")]
    [InlineData("(01)08690000000012")]             // no serial AI (21)
    [InlineData("(21)0000000001(10)LOT")]          // no GTIN AI (01)
    public async Task Verify_PrintedSerialWithMalformedBarcode_IsAlwaysRejected(string barcode)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var id = await PrintedSerialAsync(db, wo.Id);
        await SetBarcodeAsync(db, id, barcode);

        var result = await db.Camera().VerifyAsync(id);

        Assert.False(result.Success);
        Assert.Equal("GS1 format error", result.Message);
        Assert.Equal(barcode, result.ScannedBarcode);
        Assert.Equal(barcode, result.ExpectedBarcode);
        Assert.Equal(SerialNumberStatus.Rejected, await db.StatusOfAsync(id));
    }

    [Fact]
    public async Task Verify_PrintedSerial_OutcomeMatchesPersistedStatus_AndCorruptionIsOneCharacter()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(20);
        var serials = await db.SerialsAsync(wo.Id);
        foreach (var s in serials)
            await db.SetStatusAsync(wo.Id, serials.IndexOf(s), SerialNumberStatus.Printed);
        var camera = db.Camera();

        foreach (var s in serials)
        {
            var result = await camera.VerifyAsync(s.Id);

            Assert.Equal(s.GS1Barcode, result.ExpectedBarcode);
            if (result.Success)
            {
                Assert.Equal("Verification successful", result.Message);
                Assert.Equal(s.GS1Barcode, result.ScannedBarcode);
                Assert.Equal(SerialNumberStatus.Verified, await db.StatusOfAsync(s.Id));
            }
            else
            {
                Assert.Equal("Barcode could not be read or is invalid (simulated)", result.Message);
                Assert.Equal(SerialNumberStatus.Rejected, await db.StatusOfAsync(s.Id));
                Assert.Equal(s.GS1Barcode.Length, result.ScannedBarcode.Length);
                var differing = Enumerable.Range(0, s.GS1Barcode.Length).Where(i => s.GS1Barcode[i] != result.ScannedBarcode[i]).ToList();
                Assert.Single(differing);
                Assert.Equal('?', result.ScannedBarcode[differing[0]]);
            }
        }
    }

    // --- Verify (batch) ---

    [Fact]
    public async Task VerifyBatch_UnknownWorkOrder_Throws()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => db.Camera().VerifyBatchAsync(Guid.NewGuid()));
        Assert.Equal("Work order not found", ex.Message);
    }

    [Fact]
    public async Task VerifyBatch_NothingPrinted_ReturnsEmptyResult()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(3);

        var result = await db.Camera().VerifyBatchAsync(wo.Id);

        Assert.Equal(0, result.Total);
        Assert.Equal(0, result.Verified);
        Assert.Equal(0, result.Rejected);
        Assert.Empty(result.Details);
        Assert.Equal(3, (await db.StatusCountsAsync(wo.Id))[SerialNumberStatus.Generated]);
    }

    [Fact]
    public async Task VerifyBatch_ProcessesOnlyPrintedSerials_InOrder_AndCountsAddUp()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(10);
        var all = await db.SerialsAsync(wo.Id);
        for (var i = 0; i < 6; i++)
            await db.SetStatusAsync(wo.Id, i, SerialNumberStatus.Printed);
        await db.SetStatusAsync(wo.Id, 6, SerialNumberStatus.Verified);

        var result = await db.Camera().VerifyBatchAsync(wo.Id);

        Assert.Equal(6, result.Total);
        Assert.Equal(all.Take(6).Select(s => s.Id), result.Details.Select(d => d.SerialNumberId));
        Assert.Equal(result.Total, result.Verified + result.Rejected);
        Assert.Equal(result.Verified, result.Details.Count(d => d.Success));

        var counts = await db.StatusCountsAsync(wo.Id);
        // Serials that were not Printed stay as they were: 1 Verified before + the new ones, 3 Generated
        Assert.Equal(result.Verified + 1, counts.GetValueOrDefault(SerialNumberStatus.Verified));
        Assert.Equal(result.Rejected, counts.GetValueOrDefault(SerialNumberStatus.Rejected));
        Assert.Equal(3, counts[SerialNumberStatus.Generated]);
        Assert.False(counts.ContainsKey(SerialNumberStatus.Printed));
    }

    [Fact]
    public async Task VerifyBatch_RejectsTamperedBarcodes_AndVerifiesNoTamperedOne()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(4);
        var ids = new List<Guid>();
        for (var i = 0; i < 4; i++)
            ids.Add(await PrintedSerialAsync(db, wo.Id, i));
        await SetBarcodeAsync(db, ids[1], "garbage");
        await SetBarcodeAsync(db, ids[3], "");

        var result = await db.Camera().VerifyBatchAsync(wo.Id);

        Assert.Equal(4, result.Total);
        Assert.True(result.Rejected >= 2);
        Assert.False(result.Details.Single(d => d.SerialNumberId == ids[1]).Success);
        Assert.False(result.Details.Single(d => d.SerialNumberId == ids[3]).Success);
        Assert.Equal(SerialNumberStatus.Rejected, await db.StatusOfAsync(ids[1]));
        Assert.Equal(SerialNumberStatus.Rejected, await db.StatusOfAsync(ids[3]));
    }

    // --- Retry (manual check) ---

    [Fact]
    public async Task RetryVerify_UnknownSerial_ReportsNotFound()
    {
        using var db = new TestDb();

        var result = await db.Camera().RetryVerifyAsync(Guid.NewGuid());

        Assert.False(result.Success);
        Assert.Equal("Serial number not found", result.Message);
    }

    [Theory]
    [InlineData(SerialNumberStatus.Generated)]
    [InlineData(SerialNumberStatus.Printed)]
    [InlineData(SerialNumberStatus.Verified)]
    [InlineData(SerialNumberStatus.Aggregated)]
    public async Task RetryVerify_OnlyRejectedSerialsQualify_OthersAreUnchanged(SerialNumberStatus status)
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, status);

        var result = await db.Camera().RetryVerifyAsync(serial.Id);

        Assert.False(result.Success);
        Assert.Contains($"Only rejected serials can be retried. Current status: {status}", result.Message);
        Assert.Equal(serial.GS1Barcode, result.ExpectedBarcode);
        Assert.Equal(status, await db.StatusOfAsync(serial.Id));
    }

    [Fact]
    public async Task RetryVerify_RejectedSerial_BecomesVerified_WithBarcodeEchoed()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Rejected);

        var result = await db.Camera().RetryVerifyAsync(serial.Id);

        Assert.True(result.Success);
        Assert.Equal("Manual verification successful", result.Message);
        Assert.Equal(serial.GS1Barcode, result.ScannedBarcode);
        Assert.Equal(serial.GS1Barcode, result.ExpectedBarcode);
        Assert.Equal(SerialNumberStatus.Verified, await db.StatusOfAsync(serial.Id));
    }

    [Fact]
    public async Task RetryVerify_SerialRejectedForFormatError_IsAcceptedManually()
    {
        // Documents current behaviour: the manual check does not look at the barcode, so a unit rejected for a
        // malformed barcode can be forced to Verified (see report: the retry path skips the GS1 format check).
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var id = await PrintedSerialAsync(db, wo.Id);
        await SetBarcodeAsync(db, id, "garbage");
        Assert.Equal("GS1 format error", (await db.Camera().VerifyAsync(id)).Message);

        var retry = await db.Camera().RetryVerifyAsync(id);

        Assert.True(retry.Success);
        Assert.Equal(SerialNumberStatus.Verified, await db.StatusOfAsync(id));
    }

    [Fact]
    public async Task RetryVerify_SecondRetryIsRefused_BecauseTheSerialIsVerifiedNow()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(1);
        var serial = await db.SetStatusAsync(wo.Id, 0, SerialNumberStatus.Rejected);
        await db.Camera().RetryVerifyAsync(serial.Id);

        var second = await db.Camera().RetryVerifyAsync(serial.Id);

        Assert.False(second.Success);
        Assert.Contains("Verified", second.Message);
    }

    // --- Soft-deleted parents ---

    [Fact]
    public async Task AfterWorkOrderWasSoftDeleted_SerialsAreNotFound_AndBatchThrows()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(2);
        var id = await PrintedSerialAsync(db, wo.Id);
        Assert.True(await db.WorkOrders.DeleteAsync(wo.Id));

        Assert.Equal("Serial number not found", (await db.Camera().VerifyAsync(id)).Message);
        Assert.Equal("Serial number not found", (await db.Camera().RetryVerifyAsync(id)).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => db.Camera().VerifyBatchAsync(wo.Id));
        var row = await db.Context.SerialNumbers.IgnoreQueryFilters().SingleAsync(s => s.Id == id);
        Assert.Equal(SerialNumberStatus.Printed, row.Status);
    }

    // --- Printer and camera together ---

    [Fact]
    public async Task PrintThenVerify_EveryUnitEndsVerifiedOrRejected_AndRejectedOnesCanBeRecovered()
    {
        using var db = new TestDb();
        var wo = await db.CreateWorkOrderAsync(10);
        for (var i = 0; i < 40 && (await db.StatusCountsAsync(wo.Id)).ContainsKey(SerialNumberStatus.Generated); i++)
            await db.Printer().PrintBatchAsync(wo.Id);

        var verify = await db.Camera().VerifyBatchAsync(wo.Id);
        Assert.Equal(10, verify.Total);

        var rejected = (await db.SerialsAsync(wo.Id)).Where(s => s.Status == SerialNumberStatus.Rejected).ToList();
        Assert.Equal(verify.Rejected, rejected.Count);
        foreach (var s in rejected)
            Assert.True((await db.Camera().RetryVerifyAsync(s.Id)).Success);

        Assert.Equal(new Dictionary<SerialNumberStatus, int> { [SerialNumberStatus.Verified] = 10 }, await db.StatusCountsAsync(wo.Id));
    }
}
