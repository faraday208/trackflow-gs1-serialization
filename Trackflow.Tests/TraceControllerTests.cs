using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.Application.Services;
using Trackflow.Infrastructure.Data;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using static Trackflow.Tests.ApiTestHelpers;

namespace Trackflow.Tests;

/// <summary>GET /api/trace: an SSCC, a serial number or the element string of a unit, found across all work orders.</summary>
public class TraceControllerTests
{
    private static async Task<TraceResultDto> TraceAsync(HttpClient client, string code, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.GetAsync("/api/trace?code=" + Uri.EscapeDataString(code));
        return await response.ExpectAsync<TraceResultDto>(expected);
    }

    /// <summary>5 serials in boxes of 2 on pallets of 2: pallet 1 holds boxes of 2 and 2, pallet 2 holds the box with 1.</summary>
    private static async Task<WorkOrderDetailDto> AggregatedAsync(HttpClient client, Guid? productId = null, int quantity = 5)
    {
        var wo = await CreateWorkOrderAsync(client, productId ?? SeedProduct1Id, quantity);
        await VerifyAllAsync(client, wo.Id);
        await client.PostAsync($"/api/workorders/{wo.Id}/aggregate", null);
        return await DetailAsync(client, wo.Id);
    }

    private static string Bracketed(SerialNumberDto serial) => serial.GS1Barcode;

    // --- Each form of code ---

    [Fact]
    public async Task Sscc_OfABox_ReturnsTheChainFromTheWorkOrderDown()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var pallet = detail.PackingUnits.First();
        var box = pallet.Children.First();

        var result = await TraceAsync(client, box.SSCC);

        Assert.Equal(TraceCodeKind.Sscc, result.Kind);
        Assert.Equal(box.SSCC, result.Query);
        Assert.False(result.Truncated);
        var match = Assert.Single(result.Matches);
        Assert.Equal(TraceMatchLevel.Box, match.Level);
        Assert.Equal(detail.Id, match.WorkOrder.Id);
        Assert.Equal(detail.LotNumber, match.WorkOrder.LotNumber);
        Assert.Equal(detail.ExpiryDate, match.WorkOrder.ExpiryDate);
        Assert.Equal(detail.Status, match.WorkOrder.Status);
        Assert.Equal(detail.Product.Name, match.Product.Name);
        Assert.Equal(detail.Product.GTIN, match.Product.GTIN);
        Assert.Equal(detail.Customer.CompanyName, match.Customer.Name);
        Assert.Equal(detail.Customer.GLN, match.Customer.GLN);
        Assert.Equal(pallet.SSCC, match.Pallet!.SSCC);
        Assert.Equal(pallet.Children.Count, match.Pallet.ItemCount);
        Assert.Equal(box.Id, match.Box!.Id);
        Assert.Equal(box.ItemCount, match.Box.ItemCount);
        Assert.Null(match.Serial);
    }

    [Fact]
    public async Task Sscc_OfAPallet_HasNoBox_AndCountsItsBoxes()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var pallet = (await AggregatedAsync(client)).PackingUnits.First();

        var match = Assert.Single((await TraceAsync(client, pallet.SSCC)).Matches);

        Assert.Equal(TraceMatchLevel.Pallet, match.Level);
        Assert.Equal(pallet.Id, match.Pallet!.Id);
        Assert.Equal(pallet.Children.Count, match.Pallet.ItemCount);
        Assert.Null(match.Box);
        Assert.Null(match.Serial);
    }

    [Theory]
    [InlineData("({0})")]
    [InlineData("00{0}")]
    [InlineData("(00){0}")]
    [InlineData("  {0}  ")]
    public async Task Sscc_WrittenWithTheApplicationIdentifier_IsNormalisedToTheEighteenDigits(string form)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var box = (await AggregatedAsync(client)).PackingUnits.First().Children.First();
        var code = form.StartsWith("({0})", StringComparison.Ordinal) ? "(00)" + box.SSCC : string.Format(form, box.SSCC);

        var result = await TraceAsync(client, code);

        Assert.Equal(TraceCodeKind.Sscc, result.Kind);
        Assert.Equal(box.SSCC, result.Query);
        Assert.Equal(box.Id, Assert.Single(result.Matches).Box!.Id);
    }

    [Fact]
    public async Task SerialNumber_ReturnsTheUnitWithItsBoxAndPallet()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var pallet = detail.PackingUnits.First();
        var box = pallet.Children.First();
        var serial = detail.SerialNumbers.First(s => s.PackingUnitId == box.Id);

        var result = await TraceAsync(client, serial.Serial);

        Assert.Equal(TraceCodeKind.SerialNumber, result.Kind);
        Assert.Equal(serial.Serial, result.Query);
        var match = Assert.Single(result.Matches);
        Assert.Equal(TraceMatchLevel.Serial, match.Level);
        Assert.Equal(serial.Id, match.Serial!.Id);
        Assert.Equal(serial.Serial, match.Serial.Serial);
        Assert.Equal(SerialNumberStatus.Aggregated, match.Serial.Status);
        Assert.Equal(serial.GS1Barcode, match.Serial.GS1Barcode);
        Assert.Equal(box.Id, match.Box!.Id);
        Assert.Equal(box.ItemCount, match.Box.ItemCount);
        Assert.Equal(pallet.Id, match.Pallet!.Id);
        Assert.Equal(detail.Id, match.WorkOrder.Id);
    }

    [Fact]
    public async Task SerialNumber_NotYetPacked_HasNeitherBoxNorPallet()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var wo = await CreateWorkOrderAsync(client, SeedProduct1Id, 3);
        var serial = (await DetailAsync(client, wo.Id)).SerialNumbers.First();

        var match = Assert.Single((await TraceAsync(client, serial.Serial)).Matches);

        Assert.Equal(TraceMatchLevel.Serial, match.Level);
        Assert.Equal(SerialNumberStatus.Generated, match.Serial!.Status);
        Assert.Null(match.Box);
        Assert.Null(match.Pallet);
    }

    [Fact]
    public async Task ElementString_Bracketed_IdentifiesTheUnitByGtinAndSerial()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var serial = detail.SerialNumbers.Last();

        var result = await TraceAsync(client, Bracketed(serial));

        Assert.Equal(TraceCodeKind.ElementString, result.Kind);
        var match = Assert.Single(result.Matches);
        Assert.Equal(serial.Id, match.Serial!.Id);
        Assert.StartsWith("(01)", result.Query);
        Assert.Contains("(21)" + serial.Serial, result.Query);
    }

    [Fact]
    public async Task ElementString_Raw_WithSymbologyIdentifierAndGroupSeparator_IsTheSameUnit()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var serial = detail.SerialNumbers.First();
        var gtin14 = detail.Product.GTIN.PadLeft(14, '0');
        var expiry = detail.ExpiryDate.ToString("yyMMdd");
        // As a scanner reads the DataMatrix: ]d2, the serial ends with GS because another element follows
        var raw = $"]d201{gtin14}21{serial.Serial}\u001d17{expiry}10{detail.LotNumber}";

        var result = await TraceAsync(client, raw);

        Assert.Equal(TraceCodeKind.ElementString, result.Kind);
        Assert.Equal(serial.Id, Assert.Single(result.Matches).Serial!.Id);
        Assert.Equal($"(01){gtin14}(21){serial.Serial}(17){expiry}(10){detail.LotNumber}", result.Query);
    }

    [Fact]
    public async Task ElementString_RawWithoutSymbologyIdentifier_IsRecognisedToo()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var serial = detail.SerialNumbers.First();

        var result = await TraceAsync(client, $"01{detail.Product.GTIN.PadLeft(14, '0')}21{serial.Serial}");

        Assert.Equal(TraceCodeKind.ElementString, result.Kind);
        Assert.Equal(serial.Id, Assert.Single(result.Matches).Serial!.Id);
    }

    [Fact]
    public async Task ElementString_WithAnSsccOnly_IsAnSsccSearch()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var box = (await AggregatedAsync(client)).PackingUnits.First().Children.First();

        var result = await TraceAsync(client, $"(00){box.SSCC}");

        Assert.Equal(TraceCodeKind.Sscc, result.Kind);
        Assert.Equal(box.Id, Assert.Single(result.Matches).Box!.Id);
    }

    [Fact]
    public async Task ElementString_OfAnotherProduct_DoesNotMatchTheSameSerial()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var other = await CreateProductAsync(client, SeedCustomerId, "Other product");
        var serial = detail.SerialNumbers.First();

        // Same serial, a GTIN that has no work order: the element string names a unit that does not exist
        var result = await TraceAsync(client, $"(01){other.GTIN.PadLeft(14, '0')}(21){serial.Serial}");

        Assert.Equal(TraceCodeKind.ElementString, result.Kind);
        Assert.Empty(result.Matches);
    }

    // --- Several matches, nothing, the cap ---

    [Fact]
    public async Task SerialNumber_InTwoProducts_ListsBothAndTheElementStringPicksOne()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var first = await AggregatedAsync(client, SeedProduct1Id, 3);
        var second = await AggregatedAsync(client, (await CreateProductAsync(client, SeedCustomerId, "Second product")).Id, 3);
        var serial = first.SerialNumbers.First().Serial;
        Assert.Equal(serial, second.SerialNumbers.First().Serial); // serials are unique per GTIN, not globally

        var result = await TraceAsync(client, serial);

        Assert.Equal(2, result.Matches.Count);
        Assert.False(result.Truncated);
        Assert.Equal([second.Id, first.Id], result.Matches.Select(m => m.WorkOrder.Id)); // newest work order first
        Assert.NotEqual(result.Matches[0].Product.GTIN, result.Matches[1].Product.GTIN);

        var byElementString = await TraceAsync(client, second.SerialNumbers.First().GS1Barcode);
        Assert.Equal(second.Id, Assert.Single(byElementString.Matches).WorkOrder.Id);
    }

    [Fact]
    public async Task WellFormedCodeThatNothingCarries_IsAnEmptySearch_NotAnError()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        await AggregatedAsync(client);

        var serial = await TraceAsync(client, "NO-SUCH-SERIAL");
        var sscc = await TraceAsync(client, "006141410000000012");

        Assert.Empty(serial.Matches);
        Assert.Equal(TraceCodeKind.SerialNumber, serial.Kind);
        Assert.Empty(sscc.Matches);
        Assert.Equal(TraceCodeKind.Sscc, sscc.Kind);
        Assert.False(sscc.Truncated);
    }

    [Fact]
    public async Task ManyMatches_AreCappedAtTwenty_AndSaySo()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        // 21 products, each with a work order that starts at serial 1: the serial 0000000001 is carried 21 times
        for (var i = 0; i < TraceService.MaxMatches + 1; i++)
        {
            var product = await CreateProductAsync(client, SeedCustomerId, "Product " + i);
            await CreateWorkOrderAsync(client, product.Id, 1);
        }

        var result = await TraceAsync(client, "0000000001");

        Assert.Equal(TraceService.MaxMatches, result.Matches.Count);
        Assert.True(result.Truncated);
    }

    // --- Malformed input ---

    [Theory]
    [InlineData("", "Enter a code")]
    [InlineData("   ", "Enter a code")]
    [InlineData("a b", "GS1 character set")]
    [InlineData("tab\there", "control characters")]
    [InlineData("(01)06141411234", "Not a readable GS1 element string")]
    [InlineData("(99)123", "Not a readable GS1 element string")]
    [InlineData("(01)00614141123453(21)1", "check digit")]
    [InlineData("(01)00614141123452", "needs both (01) GTIN and (21) serial number")]
    [InlineData("(17)281231", "needs both (01) GTIN and (21) serial number")]
    [InlineData("(00)006141410000000019", "check digit")]
    [InlineData("00006141410000000019", "check digit")]
    public async Task MalformedCode_Is400_WithAHelpfulDetail(string code, string detailPart)
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/trace?code=" + Uri.EscapeDataString(code));

        Assert.Contains(detailPart, await ProblemDetailAsync(response, HttpStatusCode.BadRequest), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingCodeParameter_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/trace");

        Assert.Contains("Enter a code", await ProblemDetailAsync(response, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task TooLongCode_Is400()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        Assert.Contains("too long", await ProblemDetailAsync(
            await client.GetAsync("/api/trace?code=" + new string('1', TraceService.MaxCodeLength + 1)), HttpStatusCode.BadRequest));
        Assert.Contains("at most 50 characters", await ProblemDetailAsync(
            await client.GetAsync("/api/trace?code=" + new string('A', TraceService.MaxSerialLength + 1)), HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task EighteenDigitsWithAWrongCheckDigit_AreSearchedAsASerialNumber()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();

        var result = await TraceAsync(client, "006141410000000019");

        Assert.Equal(TraceCodeKind.SerialNumber, result.Kind);
        Assert.Empty(result.Matches);
    }

    // --- Deleted rows ---

    [Fact]
    public async Task SoftDeletedUnits_AndTheirSerials_AreNotReturned()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var box = detail.PackingUnits.First().Children.First();
        var serial = detail.SerialNumbers.First(s => s.PackingUnitId == box.Id);

        await MarkDeletedAsync(factory, db => db.PackingUnits.IgnoreQueryFilters().Where(p => p.Id == box.Id));
        Assert.Empty((await TraceAsync(client, box.SSCC)).Matches);
        // the serial is still found, and it is no longer in that box
        var match = Assert.Single((await TraceAsync(client, serial.Serial)).Matches);
        Assert.Null(match.Box);

        await MarkDeletedAsync(factory, db => db.SerialNumbers.IgnoreQueryFilters().Where(s => s.Id == serial.Id));
        Assert.Empty((await TraceAsync(client, serial.Serial)).Matches);
        Assert.Empty((await TraceAsync(client, serial.GS1Barcode)).Matches);
    }

    [Fact]
    public async Task DeletedWorkOrder_ThroughTheApi_HidesEverythingItCarried()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var pallet = detail.PackingUnits.First();

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/workorders/{detail.Id}")).StatusCode);

        Assert.Empty((await TraceAsync(client, pallet.SSCC)).Matches);
        Assert.Empty((await TraceAsync(client, detail.SerialNumbers.First().Serial)).Matches);
    }

    [Fact]
    public async Task RowsOfADeletedWorkOrder_AreHidden_EvenWhenOnlyTheWorkOrderRowIsFlagged()
    {
        using var factory = new ApiFactory(null);
        using var client = factory.CreateClient();
        var detail = await AggregatedAsync(client);
        var pallet = detail.PackingUnits.First();
        Assert.Single((await TraceAsync(client, pallet.SSCC)).Matches);

        // The children keep their own flags clear: the answer must not depend on the cascade of the delete
        await MarkDeletedAsync(factory, db => db.WorkOrders.IgnoreQueryFilters().Where(w => w.Id == detail.Id));

        Assert.Empty((await TraceAsync(client, pallet.SSCC)).Matches);
        Assert.Empty((await TraceAsync(client, pallet.Children.First().SSCC)).Matches);
        Assert.Empty((await TraceAsync(client, detail.SerialNumbers.First().Serial)).Matches);
        Assert.Empty((await TraceAsync(client, detail.SerialNumbers.First().GS1Barcode)).Matches);
    }

    private static async Task MarkDeletedAsync<T>(ApiFactory factory, Func<AppDbContext, IQueryable<T>> rows)
        where T : Trackflow.Domain.Entities.BaseEntity
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var row in await rows(db).ToListAsync())
            row.MarkDeleted();
        await db.SaveChangesAsync();
    }

    // --- Access ---

    [Fact]
    public async Task IsOpenWithoutTheKey_WhenOneIsConfigured()
    {
        using var factory = new ConfiguredApiFactory();
        using var client = factory.CreateApiClient(withKey: false);

        var result = await TraceAsync(client, "NO-SUCH-SERIAL");

        Assert.Empty(result.Matches);
    }

    // --- Unit tests of the interpretation ---

    [Theory]
    [InlineData("0000000001", TraceCodeKind.SerialNumber, null, "0000000001")]
    [InlineData("006141410000000012", TraceCodeKind.Sscc, "006141410000000012", "006141410000000012")]
    [InlineData("00006141410000000012", TraceCodeKind.Sscc, "006141410000000012", null)]
    [InlineData("(00)006141410000000012", TraceCodeKind.Sscc, "006141410000000012", null)]
    [InlineData("AB-12.x", TraceCodeKind.SerialNumber, null, "AB-12.x")]
    public void Interpret_RecognisesTheForms(string code, TraceCodeKind kind, string? sscc, string? serial)
    {
        var interpretation = new TraceService(null!, new Trackflow.Application.GS1.GS1Parser()).Interpret(code);

        Assert.Equal(kind, interpretation.Kind);
        Assert.Equal(sscc, interpretation.Sscc);
        Assert.Equal(serial, interpretation.Serial);
    }

    [Fact]
    public void Interpret_GtinForms_CoverTheWaysAProductStoresIt()
    {
        var parser = new Trackflow.Application.GS1.GS1Parser();
        var interpretation = new TraceService(null!, parser).Interpret("(01)00614141123452(21)7");

        // GTIN-14, the GTIN-13 and GTIN-12 without their leading zeros; GTIN-8 needs six zeros
        Assert.Equal(["00614141123452", "0614141123452", "614141123452"], interpretation.Gtins!);
    }
}
