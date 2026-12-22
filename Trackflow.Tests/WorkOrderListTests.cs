using System.Net;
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

public class WorkOrderListQueryTests
{
    [Fact]
    public void Defaults_AreNewestFirst_AllStatuses_AndStayOutOfTheAddress()
    {
        var query = WorkOrderListQuery.From(null, null, null, null);

        Assert.Null(query.Status);
        Assert.Equal("created", query.Column);
        Assert.True(query.Descending);
        Assert.False(query.IsFiltered);
        Assert.All(query.ToParameters().Values, Assert.Null);
    }

    [Theory]
    [InlineData("InProgress", "ibu", "lot", "asc", "InProgress", "ibu", "lot", false)]
    [InlineData("inprogress", null, "quantity", "desc", "InProgress", "", "quantity", true)]
    [InlineData("nonsense", null, "nope", "sideways", null, "", "created", true)]  // unknown values fall back, they never fail
    [InlineData("42", null, "status", null, null, "", "status", false)]
    public void IsReadFromTheQueryString_AndUnknownValuesFallBack(string? status, string? text, string? sort, string? dir,
        string? expectedStatus, string expectedText, string expectedColumn, bool expectedDescending)
    {
        var query = WorkOrderListQuery.From(status, text, sort, dir);

        Assert.Equal(expectedStatus, query.Status?.ToString());
        Assert.Equal(expectedText, query.Text);
        Assert.Equal(expectedColumn, query.Column);
        Assert.Equal(expectedDescending, query.Descending);
    }

    [Fact]
    public void ToParameters_RoundTrips_AndWritesOnlyWhatIsNotDefault()
    {
        var query = new WorkOrderListQuery(WorkOrderStatus.Completed, "NP4", "lot", Descending: false);
        var parameters = query.ToParameters();

        Assert.Equal("Completed", parameters["status"]);
        Assert.Equal("NP4", parameters["q"]);
        Assert.Equal("lot", parameters["sort"]);
        Assert.Equal("asc", parameters["dir"]);
        var back = WorkOrderListQuery.From((string?)parameters["status"], (string?)parameters["q"], (string?)parameters["sort"], (string?)parameters["dir"]);
        Assert.Equal(query, back);

        // oldest first on the default column is a choice, so it is written
        Assert.Equal("asc", new WorkOrderListQuery(Descending: false).ToParameters()["dir"]);
    }

    [Fact]
    public void Filter_MatchesLotProductGtinAndCustomer_WithoutRegardToCase_AndIgnoresSpacesAroundTheText()
    {
        var a = new WorkOrderDto { Id = Guid.NewGuid(), LotNumber = "NP40100", ProductName = "Ibuprofen 400 mg", GTIN = "00614141123604", Status = WorkOrderStatus.Completed };
        var b = new WorkOrderDto { Id = Guid.NewGuid(), LotNumber = "TV1180-01", ProductName = "Nitrile gloves", GTIN = "09501101200308", Status = WorkOrderStatus.InProgress };
        Func<WorkOrderDto, string?> customer = o => o == a ? "Norlavia Pharma Ltd." : "Tervane Medical Devices Ltd.";

        Assert.Equal([a], new WorkOrderListQuery(Text: " IBU ").Filter([a, b], customer));
        Assert.Equal([b], new WorkOrderListQuery(Text: "tv1180").Filter([a, b], customer));
        Assert.Equal([a], new WorkOrderListQuery(Text: "norlavia").Filter([a, b], customer));
        Assert.Equal([b], new WorkOrderListQuery(Text: "9501101").Filter([a, b], customer));
        Assert.Equal([b], new WorkOrderListQuery(WorkOrderStatus.InProgress).Filter([a, b], customer));
        Assert.Empty(new WorkOrderListQuery(WorkOrderStatus.InProgress, "ibu").Filter([a, b], customer));
        Assert.Equal([a, b], new WorkOrderListQuery(Text: "  ").Filter([a, b], customer));
    }

    [Theory]
    [InlineData(41, 41, 3, "41 work orders, 3 in progress")]
    [InlineData(41, 41, 0, "41 work orders")]
    [InlineData(12, 41, 2, "12 of 41 work orders, 2 in progress")]
    [InlineData(1, 1, 0, "1 work order")]
    [InlineData(0, 41, 0, "0 of 41 work orders")]
    public void CountLine_SaysHowManyAreShown(int shown, int total, int inProgress, string expected) =>
        Assert.Equal(expected, WorkOrderListQuery.CountLine(shown, total, inProgress));
}

public class WorkOrderListPageTests : BunitContext
{
    private readonly List<ProductDto> _products;
    private readonly List<WorkOrderDto> _orders;
    private readonly StatsDto _stats = new() { WorkOrders = 5, SerialNumbers = 6924, Aggregated = 5100, Boxes = 330, Pallets = 52, Rejected = 7 };
    private HttpStatusCode _statsStatus = HttpStatusCode.OK;

    public WorkOrderListPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var norlavia = Guid.NewGuid();
        var tervane = Guid.NewGuid();
        _products =
        [
            new ProductDto { Id = Guid.NewGuid(), CustomerId = norlavia, CustomerName = "Norlavia Pharma Ltd.", GTIN = "00614141123604", Name = "Ibuprofen 400 mg" },
            new ProductDto { Id = Guid.NewGuid(), CustomerId = tervane, CustomerName = "Tervane Medical Devices Ltd.", GTIN = "09501101200308", Name = "Nitrile gloves" }
        ];
        WorkOrderDto Order(int product, string lot, int quantity, WorkOrderStatus status, int daysAgo) => new()
        {
            Id = Guid.NewGuid(), ProductId = _products[product].Id, ProductName = _products[product].Name, GTIN = _products[product].GTIN,
            LotNumber = lot, Quantity = quantity, Status = status,
            CreatedAt = new DateTimeOffset(2026, 12, 21, 9, 40, 0, TimeSpan.Zero).AddDays(-daysAgo), ExpiryDate = new DateOnly(2028, 12, 31)
        };
        // The API answers newest first
        _orders =
        [
            Order(0, "NP40110", 120, WorkOrderStatus.Created, 1),
            Order(1, "TV1190-02", 400, WorkOrderStatus.InProgress, 2),
            Order(0, "NP40106", 240, WorkOrderStatus.Completed, 9),
            Order(1, "TV1184-01", 600, WorkOrderStatus.Completed, 20),
            Order(0, "NP40100", 96, WorkOrderStatus.Cancelled, 30)
        ];
        var handler = new StubApiHandler(Respond);
        Services.AddSingleton(new TrackflowApi(new HttpClient(handler) { BaseAddress = new Uri("http://panel.test/") }));
        // Never loaded: a visitor who cannot sign in (the list then shows no sign-in link and no "New work order" button)
        Services.AddSingleton(sp => new OperatorSession(sp.GetRequiredService<TrackflowApi>(), new PanelMeta(sp.GetRequiredService<TrackflowApi>())));
    }

    private HttpResponseMessage Respond(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        "/api/workorders" => StubApiHandler.Json(_orders),
        "/api/products" => StubApiHandler.Json(_products),
        "/api/stats" when _statsStatus != HttpStatusCode.OK => StubApiHandler.Problem(_statsStatus, "down"),
        "/api/stats" => StubApiHandler.Json(_stats),
        _ => StubApiHandler.Problem(HttpStatusCode.NotFound, "no")
    };

    private IRenderedComponent<WorkOrders> Open(string query = "")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("/work-orders" + query);
        var cut = Render<WorkOrders>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".list-count")));
        return cut;
    }

    private static List<string> Lots(IRenderedComponent<WorkOrders> cut) => cut.FindAll("tbody tr").Select(r => r.QuerySelector("th a")!.TextContent).ToList();

    private string Address => new Uri(Services.GetRequiredService<NavigationManager>().Uri).PathAndQuery;

    [Fact]
    public void The_list_opens_newest_first_with_a_count_line_totals_and_unambiguous_dates()
    {
        var cut = Open();

        Assert.Equal(["NP40110", "TV1190-02", "NP40106", "TV1184-01", "NP40100"], Lots(cut));
        Assert.Equal("5 work orders, 1 in progress", cut.Find(".list-count").TextContent);
        Assert.Contains("Created", cut.Find("th[aria-sort=descending]").TextContent);
        Assert.Matches(@"2026-12-20\s*09:40", cut.Find("tbody tr").TextContent);
        Assert.Contains("Norlavia Pharma Ltd.", cut.Find("tbody tr").TextContent);

        var totals = cut.Find(".totals").TextContent;
        Assert.Contains("6,924", totals);
        Assert.Contains("5,100", totals);
        Assert.Contains("330", totals);
        Assert.Contains("52", totals);
        Assert.Matches(@"7\s*\(0\.1%\)", totals);
    }

    [Fact]
    public void The_status_filter_narrows_the_list_and_lives_in_the_address()
    {
        var cut = Open();

        cut.Find("#filter-status").Change("Completed");

        Assert.Equal(["NP40106", "TV1184-01"], Lots(cut));
        Assert.Equal("2 of 5 work orders", cut.Find(".list-count").TextContent);
        Assert.Equal("/work-orders?status=Completed", Address);
    }

    [Fact]
    public void The_text_filter_searches_lot_product_and_customer_and_clearing_it_restores_the_list()
    {
        var cut = Open();

        cut.Find("#filter-text").Input("tervane");
        Assert.Equal(["TV1190-02", "TV1184-01"], Lots(cut));
        Assert.Equal("/work-orders?q=tervane", Address);

        cut.Find(".list-filters button.link").Click(); // Clear filters
        Assert.Equal(5, Lots(cut).Count);
        Assert.Equal("/work-orders", Address);
    }

    [Fact]
    public void A_filter_that_matches_nothing_says_so_and_offers_the_whole_list()
    {
        var cut = Open("?status=Cancelled&q=tervane");

        Assert.Empty(cut.FindAll("table"));
        Assert.Contains("No work order matches", cut.Find(".list-empty").TextContent);
        Assert.Equal("0 of 5 work orders", cut.Find(".list-count").TextContent);

        cut.Find(".list-empty button").Click();
        Assert.Equal(5, Lots(cut).Count);
    }

    [Fact]
    public void A_shared_address_restores_filter_and_sort()
    {
        var cut = Open("?status=Completed&sort=quantity&dir=desc");

        Assert.Equal(["TV1184-01", "NP40106"], Lots(cut));
        Assert.Equal("Completed", cut.Find("#filter-status").GetAttribute("value") ?? cut.Find("#filter-status option[selected]").GetAttribute("value"));
    }

    [Fact]
    public void Sort_headers_sort_the_filtered_list_and_write_the_sort_to_the_address()
    {
        var cut = Open();

        cut.FindAll("th button.sort").First(b => b.TextContent.Contains("Quantity")).Click();
        Assert.Equal(["NP40100", "NP40110", "NP40106", "TV1190-02", "TV1184-01"], Lots(cut)); // 96, 120, 240, 400, 600
        Assert.Equal("/work-orders?sort=quantity&dir=asc", Address);

        cut.FindAll("th button.sort").First(b => b.TextContent.Contains("Quantity")).Click();
        Assert.Equal(["TV1184-01", "TV1190-02", "NP40106", "NP40110", "NP40100"], Lots(cut));
        Assert.Equal("/work-orders?sort=quantity&dir=desc", Address);
    }

    [Fact]
    public void Without_the_stats_or_the_products_the_list_still_works_without_the_overview_and_the_customer_column()
    {
        _statsStatus = HttpStatusCode.ServiceUnavailable;
        var cut = Open();

        Assert.Empty(cut.FindAll(".totals"));
        Assert.Equal(5, Lots(cut).Count);
    }
}

public class StatsStripTests : BunitContext
{
    [Fact]
    public void Numbers_are_grouped_and_the_rejected_share_is_computed_from_the_totals()
    {
        var cut = Render<StatsStrip>(p => p.Add(c => c.Stats, new StatsDto { SerialNumbers = 6240, Aggregated = 5000, Boxes = 512, Pallets = 61, Rejected = 38 }));

        Assert.Equal(["Serial numbers", "In boxes", "Boxes", "Pallets", "Rejected"], cut.FindAll("dt").Select(d => d.TextContent));
        Assert.Equal("6,240", cut.FindAll("dd")[0].TextContent);
        Assert.Contains("38", cut.FindAll("dd")[4].TextContent);
        Assert.Contains("(0.6%)", cut.FindAll("dd")[4].TextContent);
    }

    [Fact]
    public void No_rejected_units_show_a_quiet_zero_without_a_percentage()
    {
        var cut = Render<StatsStrip>(p => p.Add(c => c.Stats, new StatsDto { SerialNumbers = 10 }));

        Assert.Equal("0", cut.FindAll("dd")[4].TextContent);
        Assert.NotEmpty(cut.FindAll(".totals-none"));
    }
}

public class ProductRecordLimitTests : BunitContext
{
    [Fact]
    public void A_product_with_many_work_orders_lists_the_newest_and_offers_all_of_them()
    {
        var product = new ProductDto { Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), CustomerName = "Norlavia Pharma Ltd.", GTIN = "00614141123604", Name = "Ibuprofen 400 mg" };
        var orders = Enumerable.Range(1, 20).Select(i => new WorkOrderDto { Id = Guid.NewGuid(), ProductId = product.Id, LotNumber = $"NP{40100 + i}", Quantity = 10 }).ToList();

        var cut = Render<ProductRecord>(p => p.Add(c => c.Product, product).Add(c => c.WorkOrders, orders));

        Assert.Equal(ProductRecord.Limit, cut.FindAll("tbody tr").Count);
        Assert.Equal("NP40101", cut.Find("tbody tr th a").TextContent); // the order the API gave stays
        Assert.Contains("Showing the newest 8 of 20 work orders.", cut.Find(".record-more").TextContent);

        cut.Find(".record-more button").Click();
        Assert.Equal(20, cut.FindAll("tbody tr").Count);
        cut.Find(".record-more button").Click();
        Assert.Equal(ProductRecord.Limit, cut.FindAll("tbody tr").Count);
    }

    [Fact]
    public void A_product_with_few_work_orders_shows_them_all_and_no_toggle()
    {
        var product = new ProductDto { Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), CustomerName = "x", GTIN = "00614141123604", Name = "Ibuprofen" };
        var orders = Enumerable.Range(1, ProductRecord.Limit).Select(i => new WorkOrderDto { Id = Guid.NewGuid(), ProductId = product.Id, LotNumber = $"L{i}" }).ToList();

        var cut = Render<ProductRecord>(p => p.Add(c => c.Product, product).Add(c => c.WorkOrders, orders));

        Assert.Equal(ProductRecord.Limit, cut.FindAll("tbody tr").Count);
        Assert.Empty(cut.FindAll(".record-more"));
    }
}
