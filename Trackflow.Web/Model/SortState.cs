namespace Trackflow.Web.Model;

/// <summary>The sort of a table on the page: one column, ascending or descending. Sorting happens on the loaded list.</summary>
public sealed class SortState
{
    public SortState(string column, bool descending = false)
    {
        Column = column;
        Descending = descending;
    }

    public string Column { get; private set; }
    public bool Descending { get; private set; }

    /// <summary>A click on a header: the sorted column flips its direction, another column starts ascending.</summary>
    public void Toggle(string column)
    {
        if (column == Column)
            Descending = !Descending;
        else
        {
            Column = column;
            Descending = false;
        }
    }

    /// <summary>The value of <c>aria-sort</c> for a column header.</summary>
    public string AriaSort(string column) => column != Column ? "none" : Descending ? "descending" : "ascending";

    /// <summary>Sorts a copy of <paramref name="items"/>: text without regard to case, the rest by its natural order; ties keep their order.</summary>
    public IReadOnlyList<T> Apply<T>(IEnumerable<T> items, IReadOnlyDictionary<string, Func<T, IComparable>> keys)
    {
        if (!keys.TryGetValue(Column, out var key))
            return items.ToList();
        return (Descending ? items.OrderByDescending(key, KeyComparer.Instance) : items.OrderBy(key, KeyComparer.Instance)).ToList();
    }

    private sealed class KeyComparer : IComparer<IComparable>
    {
        public static readonly KeyComparer Instance = new();

        public int Compare(IComparable? x, IComparable? y) => (x, y) switch
        {
            (string a, string b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase),
            (null, null) => 0,
            (null, _) => -1,
            (_, null) => 1,
            _ => x.CompareTo(y)
        };
    }
}
