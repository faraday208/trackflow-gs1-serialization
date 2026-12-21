namespace Trackflow.Web.Model;

/// <summary>State and callbacks the tree shares with its rows (one object instead of a long parameter list per row).</summary>
public sealed class PackTreeContext
{
    public required HashSet<string> Expanded { get; init; }
    public string? SelectedKey { get; set; }
    /// <summary>The one row that is in the tab order (roving tabindex).</summary>
    public string? FocusKey { get; set; }
    /// <summary>Changes whenever the keyboard asks for DOM focus to move; a row moves focus once per value.</summary>
    public int FocusToken { get; set; }
    public required Func<PackNode, Task> Select { get; init; }
    public required Action<PackNode> Toggle { get; init; }
    public required Action<PackNode> Focused { get; init; }
    /// <summary>A node with more children than this renders them through <c>Virtualize</c>.</summary>
    public int VirtualizeThreshold { get; init; } = 100;
    /// <summary>
    /// Height of a row in pixels, measured from the rendered row (the stylesheet owns it: <c>--row-height</c>, taller for touch).
    /// <c>Virtualize</c> needs it to lay out the rows it does not render; the default is the desktop height until the first measurement.
    /// </summary>
    public float RowHeight { get; set; } = 32;
}
