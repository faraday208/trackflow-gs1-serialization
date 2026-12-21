using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using Trackflow.Web.Components;
using Trackflow.Web.Model;
using Trackflow.Web.Pages;
using Trackflow.Web.Services;

namespace Trackflow.Tests;

/// <summary>An HttpClient that answers from a function: the panel's API calls without a server.</summary>
internal sealed class StubApiHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!.PathAndQuery);
        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value, TrackflowApi.JsonOptions), Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Problem(HttpStatusCode status, string detail) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(new { title = "Problem", status = (int)status, detail }), Encoding.UTF8, "application/problem+json") };
}

internal static class TraceFixtures
{
    public static readonly Guid WorkOrderId = Guid.NewGuid();
    public static readonly Guid PalletId = Guid.NewGuid();
    public static readonly Guid BoxId = Guid.NewGuid();
    public static readonly Guid SerialId = Guid.NewGuid();

    public static TraceMatchDto Match(TraceMatchLevel level, bool pallet = true, bool box = true, string product = "Example Tablets 20 mg") => new()
    {
        Level = level,
        WorkOrder = new TraceWorkOrderDto { Id = WorkOrderId, LotNumber = "DEMO-LOT-1", ExpiryDate = new DateOnly(2028, 12, 31), Status = WorkOrderStatus.Completed },
        Product = new TraceProductDto { Id = Guid.NewGuid(), Name = product, GTIN = "00614141123452" },
        Customer = new TraceCustomerDto { Id = Guid.NewGuid(), Name = "Example Pharma Ltd.", GLN = "0614141000005" },
        Pallet = pallet ? new TraceUnitDto { Id = PalletId, SSCC = "006141410000000043", ItemCount = 2 } : null,
        Box = box && level != TraceMatchLevel.Pallet ? new TraceUnitDto { Id = BoxId, SSCC = "006141410000000012", ItemCount = 10 } : null,
        Serial = level == TraceMatchLevel.Serial
            ? new TraceSerialDto { Id = SerialId, Serial = "0000000003", Status = SerialNumberStatus.Aggregated, GS1Barcode = "(01)00614141123452(21)0000000003(17)281231(10)DEMO-LOT-1" }
            : null
    };

    public static TraceResultDto Result(TraceCodeKind kind, string query, params TraceMatchDto[] matches) =>
        new() { Kind = kind, Query = query, Matches = matches.ToList() };
}

public class TraceResultComponentTests : BunitContext
{
    [Fact]
    public void A_serial_shows_the_block_and_the_chain_with_the_unit_marked()
    {
        var cut = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.SerialNumber, "0000000003", TraceFixtures.Match(TraceMatchLevel.Serial))));

        Assert.Equal("1 match", cut.Find("h2").TextContent);
        Assert.Contains("Read as a serial number", cut.Find(".trace-read").TextContent);
        Assert.Equal("DEMO-LOT-1", cut.Find("h3 a").TextContent);
        Assert.Equal($"work-orders/{TraceFixtures.WorkOrderId}", cut.Find("h3 a").GetAttribute("href"));
        Assert.Equal("Example Tablets 20 mg", cut.Find(".label-fields a").TextContent);
        Assert.Contains("0614141000005", cut.Find(".label-fields").TextContent);

        var rows = cut.FindAll(".chain-row");
        Assert.Equal(3, rows.Count);
        Assert.Contains("006141410000000043", rows[0].TextContent);
        Assert.Contains("2 boxes", rows[0].TextContent);
        Assert.Contains("10 units", rows[1].TextContent);
        // exactly the unit is emphasised, with a text marker and not by colour alone
        var matched = cut.FindAll(".chain-row-match");
        Assert.Equal(rows[2].OuterHtml, matched.Single().OuterHtml);
        Assert.Contains("Matched", matched.Single().TextContent);
        Assert.Equal("true", matched.Single().GetAttribute("aria-current"));
        Assert.Contains("(01)00614141123452(21)0000000003", matched.Single().TextContent);
    }

    [Fact]
    public void Every_level_links_into_the_work_order_with_its_node_in_the_address()
    {
        var cut = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.SerialNumber, "0000000003", TraceFixtures.Match(TraceMatchLevel.Serial))));

        var links = cut.FindAll(".chain-open").Select(a => a.GetAttribute("href")).ToList();

        Assert.Equal(
        [
            $"work-orders/{TraceFixtures.WorkOrderId}?node={TraceFixtures.PalletId}",
            $"work-orders/{TraceFixtures.WorkOrderId}?node={TraceFixtures.BoxId}",
            $"work-orders/{TraceFixtures.WorkOrderId}?node={TraceFixtures.SerialId}"
        ], links);
        Assert.Contains("pallet 006141410000000043 in the work order", cut.FindAll(".chain-open")[0].TextContent);
    }

    [Fact]
    public void A_box_is_the_matched_level_and_a_pallet_has_no_box_row()
    {
        var box = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.Sscc, "006141410000000012", TraceFixtures.Match(TraceMatchLevel.Box))));
        Assert.Equal(2, box.FindAll(".chain-row").Count);
        Assert.Contains("006141410000000012", box.Find(".chain-row-match").TextContent);
        Assert.Contains("Read as an SSCC", box.Find(".trace-read").TextContent);

        var pallet = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.Sscc, "006141410000000043", TraceFixtures.Match(TraceMatchLevel.Pallet))));
        Assert.Single(pallet.FindAll(".chain-row"));
        Assert.Contains("006141410000000043", pallet.Find(".chain-row-match").TextContent);
    }

    [Fact]
    public void Levels_the_unit_does_not_have_are_said_so_and_have_no_link()
    {
        var onlyBox = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.Sscc, "006141410000000012", TraceFixtures.Match(TraceMatchLevel.Box, pallet: false))));
        Assert.Contains("Not on a pallet", onlyBox.Find(".chain-row-absent").TextContent);
        Assert.Equal(2, onlyBox.FindAll(".chain-row").Count);
        Assert.Single(onlyBox.FindAll(".chain-open"));

        var loose = Render<TraceResult>(p => p.Add(c => c.Result,
            TraceFixtures.Result(TraceCodeKind.SerialNumber, "0000000003", TraceFixtures.Match(TraceMatchLevel.Serial, pallet: false, box: false))));
        Assert.Contains("Not packed into a box yet", loose.Find(".chain-row-absent").TextContent);
        Assert.Single(loose.FindAll(".chain-open")); // only the unit itself
    }

    [Fact]
    public void Several_matches_are_listed_each_with_its_own_block()
    {
        var cut = Render<TraceResult>(p => p.Add(c => c.Result, TraceFixtures.Result(TraceCodeKind.SerialNumber, "0000000001",
            TraceFixtures.Match(TraceMatchLevel.Serial), TraceFixtures.Match(TraceMatchLevel.Serial, product: "Second product"))));

        Assert.Equal("2 matches", cut.Find("h2").TextContent);
        Assert.Equal(2, cut.FindAll(".trace-match").Count);
        Assert.Equal(["Example Tablets 20 mg", "Second product"], cut.FindAll(".trace-match .label-fields > div:first-child a").Select(a => a.TextContent));
        Assert.Empty(cut.FindAll(".trace-note"));
    }

    [Fact]
    public void A_capped_list_says_so_and_how_to_narrow_it()
    {
        var matches = Enumerable.Range(0, 20).Select(_ => TraceFixtures.Match(TraceMatchLevel.Serial)).ToArray();
        var result = TraceFixtures.Result(TraceCodeKind.SerialNumber, "0000000001", matches) with { Truncated = true };

        var cut = Render<TraceResult>(p => p.Add(c => c.Result, result));

        Assert.Equal("20+ matches", cut.Find("h2").TextContent);
        Assert.Contains("Only the newest 20 matches are listed", cut.Find(".trace-note").TextContent);
        Assert.Contains("element string", cut.Find(".trace-note").TextContent);
    }

    [Theory]
    [InlineData(TraceCodeKind.Sscc, "No box or pallet of any work order has this SSCC.")]
    [InlineData(TraceCodeKind.SerialNumber, "No work order has a serial number like this.")]
    [InlineData(TraceCodeKind.ElementString, "No unit has this GTIN and serial number together.")]
    public void No_match_says_what_was_understood_and_that_nothing_carries_it(TraceCodeKind kind, string text)
    {
        var cut = Render<TraceResult>(p => p.Add(c => c.Result, TraceFixtures.Result(kind, "X-1")));

        Assert.Equal("No match", cut.Find("h2").TextContent);
        Assert.Contains("X-1", cut.Find(".trace-read").TextContent);
        Assert.Equal(text, cut.Find(".trace-none").TextContent);
        Assert.Empty(cut.FindAll(".trace-match"));
    }
}

public class TraceExamplesTests
{
    [Fact]
    public void Offers_a_serial_a_box_and_a_pallet_taken_from_the_order()
    {
        var (detail, pallet1, box1, _) = PanelFixtures.Sample();

        var examples = TraceExamples.From(detail);

        Assert.Equal(["Serial number", "Box SSCC", "Pallet SSCC"], examples.Select(e => e.Kind));
        Assert.Equal(pallet1.SSCC, examples[2].Code);
        Assert.Equal(box1.SSCC, examples[1].Code);
        // the serial is one of the first box
        Assert.Contains(detail.SerialNumbers, s => s.PackingUnitId == box1.Id && s.Serial == examples[0].Code);
    }

    [Fact]
    public void An_order_without_packing_offers_only_a_serial_and_an_empty_one_offers_nothing()
    {
        var unpacked = PanelFixtures.Detail([PanelFixtures.Serial(1, SerialNumberStatus.Generated)], []);

        Assert.Equal(["Serial number"], TraceExamples.From(unpacked).Select(e => e.Kind));
        Assert.Empty(TraceExamples.From(PanelFixtures.Detail([], [])));
    }
}

public class TracePageTests : BunitContext
{
    private readonly StubApiHandler _handler;
    private readonly (WorkOrderDetailDto Detail, PackingUnitDto Pallet, PackingUnitDto Box, PackingUnitDto Loose) _sample = PanelFixtures.Sample();

    public TracePageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _handler = new StubApiHandler(Respond);
        Services.AddSingleton(new TrackflowApi(new HttpClient(_handler) { BaseAddress = new Uri("http://panel.test/") }));
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/workorders")
            return StubApiHandler.Json(new[] { new WorkOrderDto { Id = _sample.Detail.Id, Status = WorkOrderStatus.Completed } });
        if (path.EndsWith("/detail"))
            return StubApiHandler.Json(_sample.Detail);
        var code = Uri.UnescapeDataString(request.RequestUri.Query["?code=".Length..]);
        return code switch
        {
            "BAD" => StubApiHandler.Problem(HttpStatusCode.BadRequest, "Not a readable GS1 element string: Missing ')'."),
            "DOWN" => StubApiHandler.Problem(HttpStatusCode.ServiceUnavailable, "busy"),
            "NONE" => StubApiHandler.Json(TraceFixtures.Result(TraceCodeKind.SerialNumber, "NONE")),
            _ => StubApiHandler.Json(TraceFixtures.Result(TraceCodeKind.SerialNumber, code, TraceFixtures.Match(TraceMatchLevel.Serial)))
        };
    }

    private IRenderedComponent<Trace> RenderPage(string? code)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(code is null ? "/trace" : "/trace?code=" + Uri.EscapeDataString(code));
        return Render<Trace>();
    }

    [Fact]
    public void Without_a_code_it_explains_what_can_be_entered_and_offers_examples_from_the_real_order()
    {
        var cut = RenderPage(null);

        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".examples-list a").Count));
        Assert.Equal("What you can enter", cut.Find(".forms h2").TextContent);
        Assert.Equal("SSCC, serial number or GS1 element string", cut.Find("label[for=trace-code]").TextContent);
        var codes = cut.FindAll(".examples-list a").Select(a => a.TextContent).ToList();
        Assert.Equal(_sample.Pallet.SSCC, codes[2]);
        Assert.StartsWith("http://localhost/trace?code=", cut.FindAll(".examples-list a")[0].GetAttribute("href"));
        Assert.DoesNotContain(_handler.Requests, r => r.StartsWith("/api/trace"));
    }

    [Fact]
    public void A_code_in_the_address_is_searched_and_shown_and_kept_in_the_field()
    {
        var cut = RenderPage("0000000003");

        cut.WaitForAssertion(() => Assert.Equal("1 match", cut.Find("h2").TextContent));
        Assert.Equal("0000000003", cut.Find("#trace-code").GetAttribute("value"));
        Assert.Contains("/api/trace?code=0000000003", _handler.Requests);
        Assert.Empty(cut.FindAll(".forms"));
    }

    [Fact]
    public void A_code_the_api_refuses_is_explained_at_the_field()
    {
        var cut = RenderPage("BAD");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("#trace-error")));
        var input = cut.Find("#trace-code");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal("trace-hint trace-error", input.GetAttribute("aria-describedby"));
        Assert.Contains("Missing ')'", cut.Find("#trace-error").TextContent);
        Assert.Empty(cut.FindAll(".trace-result"));
        Assert.Empty(cut.FindAll(".notice")); // not an outage
    }

    [Fact]
    public void An_unknown_but_well_formed_code_is_a_result_not_an_error()
    {
        var cut = RenderPage("NONE");

        cut.WaitForAssertion(() => Assert.Equal("No match", cut.Find("h2").TextContent));
        Assert.Null(cut.Find("#trace-code").GetAttribute("aria-invalid"));
        Assert.Empty(cut.FindAll("#trace-error"));
    }

    [Fact]
    public void An_unavailable_api_shows_the_error_panel_with_retry_and_retry_searches_again()
    {
        var cut = RenderPage("DOWN");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".notice-error")));
        Assert.Equal("The search could not be completed", cut.Find(".notice-error h2").TextContent);
        var before = _handler.Requests.Count(r => r.StartsWith("/api/trace"));

        cut.Find(".notice-error button").Click();

        cut.WaitForAssertion(() => Assert.Equal(before + 1, _handler.Requests.Count(r => r.StartsWith("/api/trace"))));
    }

    [Fact]
    public void Submitting_an_empty_field_says_what_to_enter_without_asking_the_api()
    {
        var cut = RenderPage(null);

        cut.Find("form").Submit();

        Assert.Contains("Enter a code to trace", cut.Find("#trace-error").TextContent);
        Assert.Equal("true", cut.Find("#trace-code").GetAttribute("aria-invalid"));
        Assert.DoesNotContain(_handler.Requests, r => r.StartsWith("/api/trace"));
    }

    [Fact]
    public void Submitting_a_code_puts_it_in_the_address()
    {
        var cut = RenderPage(null);

        cut.Find("#trace-code").Input("  0000000003 ");
        cut.Find("form").Submit();

        Assert.EndsWith("/trace?code=0000000003", Services.GetRequiredService<NavigationManager>().Uri);
    }
}
