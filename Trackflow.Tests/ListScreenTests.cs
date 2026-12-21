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

public class NavSectionTests
{
    [Theory]
    [InlineData("work-orders", "work-orders", true)]
    [InlineData("work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001", "work-orders", true)]
    [InlineData("work-orders/3f2b8a52-1111-4a2b-9c3d-000000000001?node=abc", "work-orders", true)]
    [InlineData("products/3f2b8a52-1111-4a2b-9c3d-000000000001", "products", true)]
    [InlineData("trace?code=0000000003", "trace", true)]
    [InlineData("trace#top", "trace", true)]
    [InlineData("Customers/", "customers", true)]
    [InlineData("products", "work-orders", false)]
    [InlineData("tracer", "trace", false)] // a longer first segment is another address
    [InlineData("products-archive/1", "products", false)]
    [InlineData("", "work-orders", false)]
    public void Marks_a_section_for_its_own_address_and_for_the_addresses_below_it(string path, string section, bool expected)
    {
        Assert.Equal(expected, NavSection.IsCurrent(path, section));
    }
}

public class SortStateTests
{
    private sealed record Row(string Name, int Size);

    private static readonly IReadOnlyDictionary<string, Func<Row, IComparable>> Keys = new Dictionary<string, Func<Row, IComparable>>
    {
        ["name"] = r => r.Name,
        ["size"] = r => r.Size
    };

    private static readonly Row[] Rows = [new("banana", 2), new("Apple", 3), new("cherry", 1), new("apricot", 3)];

    [Fact]
    public void A_click_on_the_sorted_column_flips_it_and_another_column_starts_ascending()
    {
        var sort = new SortState("name");
        Assert.Equal("ascending", sort.AriaSort("name"));
        Assert.Equal("none", sort.AriaSort("size"));

        sort.Toggle("name");
        Assert.Equal("descending", sort.AriaSort("name"));

        sort.Toggle("size");
        Assert.Equal("ascending", sort.AriaSort("size"));
        Assert.Equal("none", sort.AriaSort("name"));
    }

    [Fact]
    public void Text_sorts_without_regard_to_case_and_numbers_by_value_with_ties_in_their_order()
    {
        var sort = new SortState("name");
        Assert.Equal(["Apple", "apricot", "banana", "cherry"], sort.Apply(Rows, Keys).Select(r => r.Name));

        sort.Toggle("name");
        Assert.Equal(["cherry", "banana", "apricot", "Apple"], sort.Apply(Rows, Keys).Select(r => r.Name));

        sort.Toggle("size");
        Assert.Equal(["cherry", "banana", "Apple", "apricot"], sort.Apply(Rows, Keys).Select(r => r.Name));
        sort.Toggle("size");
        Assert.Equal(["Apple", "apricot", "banana", "cherry"], sort.Apply(Rows, Keys).Select(r => r.Name)); // size descending, the two 3s in their original order
    }

    [Fact]
    public void An_unknown_column_leaves_the_order_alone()
    {
        Assert.Equal(Rows.Select(r => r.Name), new SortState("nope").Apply(Rows, Keys).Select(r => r.Name));
    }
}

public class SortHeaderTests : BunitContext
{
    [Fact]
    public void The_header_carries_aria_sort_and_its_button_sorts_and_reports()
    {
        var sort = new SortState("name");
        var changed = 0;
        var cut = Render<SortHeader>(p => p
            .Add(c => c.Sort, sort).Add(c => c.Column, "gtin").Add(c => c.Label, "GTIN")
            .Add(c => c.OnChanged, EventCallback.Factory.Create(this, () => changed++)));

        Assert.Equal("none", cut.Find("th").GetAttribute("aria-sort"));
        Assert.Equal("GTIN", cut.Find("th button").TextContent.Trim());

        cut.Find("button").Click();

        Assert.Equal(1, changed);
        Assert.Equal("ascending", sort.AriaSort("gtin"));
        cut.Render();
        Assert.Equal("ascending", cut.Find("th").GetAttribute("aria-sort"));
    }
}

public class LockedActionsTests : BunitContext
{
    [Fact]
    public void Every_label_is_a_disabled_button_and_one_line_says_why()
    {
        var cut = Render<LockedActions>(p => p
            .Add(c => c.GroupLabel, "Product actions (locked)").Add(c => c.Labels, ["Edit", "Delete"]).Add(c => c.Verbs, "edit or delete products"));

        Assert.All(cut.FindAll("button"), b => Assert.True(b.HasAttribute("disabled")));
        Assert.Equal(["Edit", "Delete"], cut.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.Equal("Write actions need an API key; visitors are read-only.", cut.Find(".locked-note").TextContent);
        Assert.Equal("Product actions (locked)", cut.Find("[role=group]").GetAttribute("aria-label"));
    }

    [Fact]
    public void Without_a_key_requirement_it_points_at_the_api()
    {
        var cut = Render<LockedActions>(p => p
            .Add(c => c.GroupLabel, "x").Add(c => c.Labels, ["Edit"]).Add(c => c.Verbs, "edit or delete products").Add(c => c.WriteProtected, false));

        Assert.Equal("This panel is read-only; use the API to edit or delete products.", cut.Find(".locked-note").TextContent);
    }

    [Fact]
    public void The_work_order_actions_keep_their_four_buttons_and_text()
    {
        var cut = Render<WorkOrderActions>();

        Assert.Equal(["Print all", "Verify all", "Aggregate", "Reset"], cut.FindAll("button").Select(b => b.TextContent.Trim()));
        Assert.Equal("Work order actions (locked)", cut.Find("[role=group]").GetAttribute("aria-label"));
    }
}

public class RecordComponentTests : BunitContext
{
    private static readonly ProductDto Product = new()
    {
        Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), CustomerName = "Example Pharma Ltd.", GTIN = "00614141123452", Name = "Example Tablets",
        CreatedAt = new DateTimeOffset(2026, 12, 21, 18, 9, 4, TimeSpan.Zero)
    };

    private static readonly CustomerDto Customer = new()
    {
        Id = Product.CustomerId, CompanyName = "Example Pharma Ltd.", GLN = "0614141000005", Description = null,
        CreatedAt = new DateTimeOffset(2026, 12, 21, 18, 9, 4, TimeSpan.Zero)
    };

    [Fact]
    public void A_product_shows_its_fields_its_customer_and_its_work_orders_with_locked_actions()
    {
        var orders = new List<WorkOrderDto>
        {
            new() { Id = Guid.NewGuid(), ProductId = Product.Id, LotNumber = "LOT-9", Quantity = 25, Status = WorkOrderStatus.InProgress, ExpiryDate = new DateOnly(2028, 12, 31) }
        };

        var cut = Render<ProductRecord>(p => p.Add(c => c.Product, Product).Add(c => c.Customer, Customer).Add(c => c.WorkOrders, orders));

        Assert.Equal("Example Tablets", cut.Find("h2").TextContent);
        Assert.Equal("00614141123452", cut.Find(".record-fields .code").TextContent);
        Assert.Equal($"customers/{Product.CustomerId}", cut.Find(".record-fields a").GetAttribute("href"));
        Assert.Contains("0614141000005", cut.Find(".record-fields").TextContent);
        Assert.Contains("2026-12-21", cut.Find(".record-fields").TextContent);
        Assert.Equal(["Edit", "Delete"], cut.FindAll(".locked-buttons button").Select(b => b.TextContent.Trim()));
        var row = cut.Find("tbody tr");
        Assert.Equal($"work-orders/{orders[0].Id}", row.QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("In progress", row.TextContent);
        Assert.Contains("2028-12-31", row.TextContent);
    }

    [Fact]
    public void A_product_without_work_orders_says_so_and_loading_and_failure_have_their_own_states()
    {
        var none = Render<ProductRecord>(p => p.Add(c => c.Product, Product).Add(c => c.WorkOrders, []));
        Assert.Equal("No work order makes this product yet.", none.Find(".record-empty").TextContent);

        var loading = Render<ProductRecord>(p => p.Add(c => c.Product, Product));
        Assert.NotEmpty(loading.FindAll(".skeleton"));

        var retried = 0;
        var failed = Render<ProductRecord>(p => p.Add(c => c.Product, Product).Add(c => c.RelatedFailed, true)
            .Add(c => c.OnRetry, EventCallback.Factory.Create(this, () => retried++)));
        failed.Find(".note button").Click();
        Assert.Equal(1, retried);
        Assert.Empty(failed.FindAll("table"));
    }

    [Fact]
    public void A_customer_shows_its_gln_the_derived_company_prefix_and_its_products()
    {
        var products = new List<ProductDto> { Product };

        var cut = Render<CustomerRecord>(p => p.Add(c => c.Customer, Customer).Add(c => c.Products, products));

        Assert.Equal("Example Pharma Ltd.", cut.Find("h2").TextContent);
        Assert.Contains("0614141000005", cut.Find(".record-fields").TextContent);
        Assert.Equal("0614141", cut.FindAll(".record-fields .code")[1].TextContent);
        Assert.Contains("None", cut.Find(".record-fields").TextContent); // no description
        Assert.Equal($"products/{Product.Id}", cut.Find("tbody a").GetAttribute("href"));
        Assert.Equal(["Edit", "Delete"], cut.FindAll(".locked-buttons button").Select(b => b.TextContent.Trim()));
    }

    [Theory]
    [InlineData("0614141000005", "0614141")]
    [InlineData("12345", "12345")]
    public void The_company_prefix_is_the_first_seven_digits_of_the_gln(string gln, string prefix)
    {
        Assert.Equal(prefix, CustomerRecord.PrefixOf(gln));
    }
}

public class ListPageTests : BunitContext
{
    private readonly StubApiHandler _handler;
    private readonly List<ProductDto> _products;
    private readonly List<CustomerDto> _customers;
    private readonly List<WorkOrderDto> _orders;
    private HttpStatusCode _listStatus = HttpStatusCode.OK;

    public ListPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var customerA = new CustomerDto { Id = Guid.NewGuid(), CompanyName = "Zeta Pharma", GLN = "0614141000005" };
        var customerB = new CustomerDto { Id = Guid.NewGuid(), CompanyName = "Alpha Labs", GLN = "8690000000005", Description = "Second" };
        _customers = [customerA, customerB];
        _products =
        [
            new ProductDto { Id = Guid.NewGuid(), CustomerId = customerA.Id, CustomerName = customerA.CompanyName, GTIN = "00614141123452", Name = "Bravo tablets" },
            new ProductDto { Id = Guid.NewGuid(), CustomerId = customerB.Id, CustomerName = customerB.CompanyName, GTIN = "08690000000012", Name = "alpha syrup" },
            new ProductDto { Id = Guid.NewGuid(), CustomerId = customerA.Id, CustomerName = customerA.CompanyName, GTIN = "00614141123469", Name = "Charlie drops" }
        ];
        _orders =
        [
            new WorkOrderDto { Id = Guid.NewGuid(), ProductId = _products[0].Id, LotNumber = "LOT-A", Quantity = 5, Status = WorkOrderStatus.Completed },
            new WorkOrderDto { Id = Guid.NewGuid(), ProductId = _products[1].Id, LotNumber = "LOT-B", Quantity = 6, Status = WorkOrderStatus.Created }
        ];
        _handler = new StubApiHandler(Respond);
        Services.AddSingleton(new TrackflowApi(new HttpClient(_handler) { BaseAddress = new Uri("http://panel.test/") }));
        Services.AddSingleton(sp => new PanelMeta(sp.GetRequiredService<TrackflowApi>()));
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/api/meta")
            return StubApiHandler.Json(new MetaDto { Version = "2.0.0", WriteProtected = true });
        if (_listStatus != HttpStatusCode.OK && path is "/api/products" or "/api/customers")
            return StubApiHandler.Problem(_listStatus, "down");
        if (path == "/api/products")
            return StubApiHandler.Json(_products);
        if (path == "/api/customers")
            return StubApiHandler.Json(_customers);
        if (path == "/api/workorders")
            return StubApiHandler.Json(_orders);
        if (path.StartsWith("/api/customers/"))
            return StubApiHandler.Json(_customers.Single(c => c.Id == Guid.Parse(path.Split('/')[^1])));
        if (path.StartsWith("/api/products/customer/"))
            return StubApiHandler.Json(_products.Where(p => p.CustomerId == Guid.Parse(path.Split('/')[^1])).ToList());
        return StubApiHandler.Problem(HttpStatusCode.NotFound, "no");
    }

    private static Guid? IdOf(string path) => path.Split('/').Length > 2 ? Guid.Parse(path.Split('/')[2]) : null;

    private IRenderedComponent<Products> RenderProducts(string path)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(path);
        return Render<Products>(p => p.Add(c => c.Id, IdOf(path)));
    }

    private IRenderedComponent<Customers> RenderCustomers(string path)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(path);
        return Render<Customers>(p => p.Add(c => c.Id, IdOf(path)));
    }

    private static IEnumerable<string> FirstColumn(IRenderedComponent<Products> cut) =>
        cut.FindAll("tbody tr").Select(r => r.QuerySelector("th a")!.TextContent);

    [Fact]
    public void Products_are_listed_sorted_by_name_and_sortable_by_every_column()
    {
        var cut = RenderProducts("/products");
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr").Count));

        Assert.Equal(["alpha syrup", "Bravo tablets", "Charlie drops"], FirstColumn(cut));
        Assert.Equal("ascending", cut.Find("th:nth-child(1)").GetAttribute("aria-sort"));
        Assert.Equal("none", cut.Find("th:nth-child(2)").GetAttribute("aria-sort"));

        cut.Find("th:nth-child(1) button").Click();
        Assert.Equal(["Charlie drops", "Bravo tablets", "alpha syrup"], FirstColumn(cut));
        Assert.Equal("descending", cut.Find("th:nth-child(1)").GetAttribute("aria-sort"));

        cut.Find("th:nth-child(2) button").Click(); // GTIN
        Assert.Equal(["Bravo tablets", "Charlie drops", "alpha syrup"], FirstColumn(cut));

        cut.Find("th:nth-child(3) button").Click(); // customer: Alpha Labs, then Zeta Pharma twice
        Assert.Equal("alpha syrup", FirstColumn(cut).First());
    }

    [Fact]
    public void A_selected_product_shows_its_record_with_the_work_orders_that_use_it()
    {
        var product = _products[0];

        var cut = RenderProducts($"/products/{product.Id}");

        cut.WaitForAssertion(() => Assert.Contains("LOT-A", cut.Find(".record").TextContent));
        Assert.Equal("Bravo tablets", cut.Find(".record h2").TextContent);
        Assert.DoesNotContain("LOT-B", cut.Find(".record").TextContent); // the other product's work order
        Assert.Contains("Zeta Pharma", cut.Find(".record-fields").TextContent);
        Assert.Contains("0614141000005", cut.Find(".record-fields").TextContent); // the customer's GLN, loaded separately
        Assert.Equal("true", cut.Find($"a[href='products/{product.Id}']").GetAttribute("aria-current"));
        Assert.Contains("row-current", cut.Find($"a[href='products/{product.Id}']").ParentElement!.ParentElement!.ClassName);
        Assert.Contains("columns-list has-selection", cut.Find(".columns").ClassName);
    }

    [Fact]
    public void Without_a_selection_the_record_pane_invites_a_choice_and_there_is_a_locked_create_action()
    {
        var cut = RenderProducts("/products");
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr").Count));

        Assert.Equal("Select a product to see its customer and the work orders that make it.", cut.Find(".detail-empty").TextContent);
        Assert.Equal(["New product"], cut.FindAll(".locked-buttons button").Select(b => b.TextContent.Trim()));
        Assert.Empty(cut.FindAll(".record"));
    }

    [Fact]
    public void An_unknown_product_id_is_not_found_with_the_list_still_there()
    {
        var cut = RenderProducts($"/products/{Guid.NewGuid()}");

        cut.WaitForAssertion(() => Assert.Equal("Product not found", cut.Find(".detail-pane h2").TextContent));
        Assert.Equal(3, cut.FindAll("tbody tr").Count);
        Assert.Equal("products", cut.Find(".detail-pane .btn").GetAttribute("href"));
    }

    [Fact]
    public void A_failing_list_shows_the_error_panel_with_retry()
    {
        _listStatus = HttpStatusCode.ServiceUnavailable;
        var cut = RenderProducts("/products");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".notice-error")));
        Assert.Equal("Products could not be loaded", cut.Find(".notice-error h2").TextContent);

        _listStatus = HttpStatusCode.OK;
        cut.Find(".notice-error button").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("tbody tr").Count));
    }

    [Fact]
    public void Customers_are_sorted_by_company_and_a_selected_one_lists_its_products()
    {
        var zeta = _customers[0];
        var cut = RenderCustomers($"/customers/{zeta.Id}");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".record tbody tr").Count));
        Assert.Equal(["Alpha Labs", "Zeta Pharma"], cut.FindAll(".list-pane tbody th a").Select(a => a.TextContent));
        Assert.Equal("Zeta Pharma", cut.Find(".record h2").TextContent);
        Assert.Equal(["Bravo tablets", "Charlie drops"], cut.FindAll(".record tbody th a").Select(a => a.TextContent));
        Assert.Equal(["New customer"], cut.FindAll(".locked-buttons button").Select(b => b.TextContent.Trim()).Take(1));

        cut.Find("th:nth-child(2) button").Click(); // GLN
        Assert.Equal(["Zeta Pharma", "Alpha Labs"], cut.FindAll(".list-pane tbody th a").Select(a => a.TextContent)); // 0614... before 8690...
    }

    [Fact]
    public void An_unknown_customer_id_is_not_found()
    {
        var cut = RenderCustomers($"/customers/{Guid.NewGuid()}");

        cut.WaitForAssertion(() => Assert.Equal("Customer not found", cut.Find(".detail-pane h2").TextContent));
    }
}
