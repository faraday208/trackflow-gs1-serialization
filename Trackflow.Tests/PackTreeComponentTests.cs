using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;
using Trackflow.Web.Components;
using Trackflow.Web.Model;

namespace Trackflow.Tests;

public class PackTreeComponentTests : BunitContext
{
    private readonly PackTreeModel _model;
    private readonly PackingUnitDto _box1;
    private readonly List<PackNode> _selected = new();

    public PackTreeComponentTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose; // moving DOM focus is a JS call; this test does not run a browser
        var (detail, _, box1, _) = PanelFixtures.Sample();
        _model = PackTreeModel.Build(detail);
        _box1 = box1;
    }

    private IRenderedComponent<PackTree> RenderPackTree(Guid? selectedId = null) =>
        Render<PackTree>(p => p
            .Add(c => c.Model, _model)
            .Add(c => c.SelectedId, selectedId)
            .Add(c => c.OnSelect, EventCallback.Factory.Create<PackNode>(this, node => _selected.Add(node))));

    private static IEnumerable<string> Names(IRenderedComponent<PackTree> tree) =>
        tree.FindAll("[role=treeitem] > .row .row-name").Select(e => e.TextContent);

    private static IElement Row(IRenderedComponent<PackTree> tree, string name) =>
        tree.FindAll("[role=treeitem]").Single(i => i.QuerySelector(":scope > .row .row-name")!.TextContent == name);

    private static void Press(IRenderedComponent<PackTree> tree, string key) =>
        tree.Find("ul[role=tree]").KeyDown(new KeyboardEventArgs { Key = key });

    private static string FocusedName(IRenderedComponent<PackTree> tree) =>
        tree.Find("[role=treeitem][tabindex='0'] > .row .row-name").TextContent;

    [Fact]
    public void Pallets_and_groups_are_open_boxes_are_closed_and_their_serial_rows_are_not_rendered()
    {
        var tree = RenderPackTree();

        Assert.Equal(
            ["Pallet 1", "Box 1", "Box 2", "Pallet 2", "Box 3", "Not on a pallet", "Box 4", "Not packed", "0000000013", "0000000014"],
            Names(tree));
        Assert.Equal("true", Row(tree, "Pallet 1").GetAttribute("aria-expanded"));
        Assert.Equal("false", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        // the 12 packed serials of the four boxes are not in the DOM: only the 2 loose ones are
        Assert.Equal(2, tree.FindAll(".node-leaf").Count);
    }

    [Fact]
    public void Follows_the_tree_pattern_with_levels_and_one_tab_stop()
    {
        var tree = RenderPackTree();

        Assert.Equal("tree", tree.Find("ul").GetAttribute("role"));
        Assert.Equal("1", Row(tree, "Pallet 1").GetAttribute("aria-level"));
        Assert.Equal("2", Row(tree, "Box 1").GetAttribute("aria-level"));
        Assert.Single(tree.FindAll("[role=treeitem][tabindex='0']"));
        Assert.Equal("group", tree.Find("[role=treeitem] > ul").GetAttribute("role"));
        Assert.Null(Row(tree, "Not packed").GetAttribute("aria-selected")); // a group is not selectable
        Assert.Equal("false", Row(tree, "Pallet 1").GetAttribute("aria-selected"));
    }

    [Fact]
    public void Clicking_a_row_reports_the_node_and_the_selected_row_is_marked()
    {
        var tree = RenderPackTree();

        tree.FindAll("[role=treeitem] > .row").Single(r => r.TextContent.Contains("Box 2")).Click();
        Assert.Equal("Box 2", Assert.Single(_selected).Title);

        tree.Render(p => p.Add(c => c.SelectedId, _selected[0].Id));
        Assert.Equal("true", Row(tree, "Box 2").GetAttribute("aria-selected"));
        Assert.Equal("Box 2", FocusedName(tree));
    }

    [Fact]
    public void Clicking_the_row_that_is_already_selected_opens_and_closes_it_but_the_first_click_only_selects()
    {
        var tree = RenderPackTree();
        var row = () => tree.FindAll("[role=treeitem] > .row").Single(r => r.TextContent.Contains("Box 1"));

        row().Click(); // not selected yet: selects, stays closed
        Assert.Equal("false", Row(tree, "Box 1").GetAttribute("aria-expanded"));

        tree.Render(p => p.Add(c => c.SelectedId, _selected[0].Id));
        row().Click(); // selected: opens
        Assert.Equal("true", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        row().Click(); // and closes again
        Assert.Equal("false", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        Assert.Single(_selected); // none of the later clicks selected again
    }

    [Fact]
    public void A_selected_row_without_children_does_not_toggle_and_selects_again()
    {
        var serial = _model.FindById(_box1.Id)!.Children[0];
        var tree = RenderPackTree(serial.Id);

        tree.FindAll("[role=treeitem] > .row").Single(r => r.TextContent.Contains(serial.Title)).Click();

        Assert.Equal(serial.Title, Assert.Single(_selected).Title);
    }

    [Fact]
    public void The_twisty_toggles_without_selecting_and_a_leaf_has_an_inert_one()
    {
        var tree = RenderPackTree();

        tree.FindAll("[role=treeitem] > .row .twisty")[1].Click(); // Box 1
        Assert.Equal("true", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        Assert.Empty(_selected);
        Assert.Equal(5, tree.FindAll(".node-leaf > .row .twisty-none").Count); // the 3 serials of Box 1 and the 2 loose ones
    }

    [Fact]
    public void The_tree_asks_the_browser_for_the_row_height_once_so_virtualization_follows_the_stylesheet()
    {
        JSInterop.Setup<float>("trackflow.rowHeight", _ => true).SetResult(44);

        var tree = RenderPackTree();
        tree.Render(p => p.Add(c => c.SelectedId, _model.Roots[0].Id)); // a later render does not measure again

        Assert.Single(JSInterop.Invocations, i => i.Identifier == "trackflow.rowHeight");
    }

    [Fact]
    public void A_selection_from_the_address_opens_the_ancestors_of_a_serial()
    {
        var serial = _model.FindById(_box1.Id)!.Children[1];

        var tree = RenderPackTree(serial.Id);

        Assert.Equal("true", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        Assert.Equal("true", Row(tree, serial.Title).GetAttribute("aria-selected"));
        Assert.Equal(serial.Title, FocusedName(tree));
    }

    [Fact]
    public void Arrow_keys_move_between_visible_rows_and_Home_and_End_jump()
    {
        var tree = RenderPackTree();
        Assert.Equal("Pallet 1", FocusedName(tree));

        Press(tree, "ArrowDown");
        Assert.Equal("Box 1", FocusedName(tree));
        Press(tree, "ArrowDown");
        Press(tree, "ArrowDown");
        Assert.Equal("Pallet 2", FocusedName(tree));
        Press(tree, "ArrowUp");
        Assert.Equal("Box 2", FocusedName(tree));
        Press(tree, "End");
        Assert.Equal("0000000014", FocusedName(tree));
        Press(tree, "Home");
        Assert.Equal("Pallet 1", FocusedName(tree));
        Press(tree, "ArrowUp"); // already first
        Assert.Equal("Pallet 1", FocusedName(tree));
    }

    [Fact]
    public void Right_opens_a_box_then_enters_it_and_Left_closes_then_returns_to_the_parent()
    {
        var tree = RenderPackTree();
        Press(tree, "ArrowDown"); // Box 1, closed
        Assert.Equal(2, tree.FindAll(".node-leaf").Count);

        Press(tree, "ArrowRight");
        Assert.Equal("true", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        Assert.Equal(5, tree.FindAll(".node-leaf").Count); // its 3 serials joined the 2 loose ones
        Assert.Equal("Box 1", FocusedName(tree));

        Press(tree, "ArrowRight");
        Assert.Equal("0000000001", FocusedName(tree));
        Press(tree, "ArrowLeft"); // a serial has no children: go to the parent
        Assert.Equal("Box 1", FocusedName(tree));
        Press(tree, "ArrowLeft");
        Assert.Equal("false", Row(tree, "Box 1").GetAttribute("aria-expanded"));
        Assert.Equal(2, tree.FindAll(".node-leaf").Count);
        Press(tree, "ArrowLeft");
        Assert.Equal("Pallet 1", FocusedName(tree));
    }

    [Fact]
    public void Enter_and_Space_select_the_focused_row_but_only_open_a_group()
    {
        var tree = RenderPackTree();
        Press(tree, "ArrowDown");

        Press(tree, "Enter");
        Press(tree, " ");
        Assert.Equal(["Box 1", "Box 1"], _selected.Select(n => n.Title));

        Press(tree, "End");
        Press(tree, "ArrowUp");
        Press(tree, "ArrowUp");
        Assert.Equal("Not packed", FocusedName(tree));
        Press(tree, "Enter"); // a group is not selectable: it opens or closes
        Assert.Equal("false", Row(tree, "Not packed").GetAttribute("aria-expanded"));
        Assert.Equal(2, _selected.Count);
    }

    [Fact]
    public void A_collapse_that_hides_the_focused_row_leaves_its_parent_as_the_tab_stop()
    {
        var tree = RenderPackTree();
        Press(tree, "ArrowDown"); // Box 1
        tree.FindAll("[role=treeitem] > .row .twisty")[0].Click(); // close Pallet 1 with the mouse

        Assert.Equal("Pallet 1", FocusedName(tree));
        Assert.Single(tree.FindAll("[role=treeitem][tabindex='0']"));
    }

    [Fact]
    public void A_big_box_renders_its_serial_rows_through_virtualization()
    {
        var box = PanelFixtures.Unit(PackingUnitType.Box, 500);
        var serials = Enumerable.Range(1, 500).Select(i => PanelFixtures.Serial(i, SerialNumberStatus.Aggregated, box.Id));
        var model = PackTreeModel.Build(PanelFixtures.Detail(serials, [box]));
        var tree = Render<PackTree>(p => p.Add(c => c.Model, model).Add(c => c.SelectedId, model.DefaultSelection()!.Id));

        Press(tree, "ArrowRight");

        Assert.Equal("true", tree.Find("[role=treeitem]").GetAttribute("aria-expanded"));
        // Virtualize measures in the browser; without one it renders no rows, certainly not all 500
        Assert.True(tree.FindAll(".node-leaf").Count < 500);
    }
}
