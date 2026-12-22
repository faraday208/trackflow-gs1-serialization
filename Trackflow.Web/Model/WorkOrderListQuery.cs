using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Web.Model;

/// <summary>
/// What the work order list shows: a status, a text and a sort, kept in the query string so a filtered list can be shared
/// and survives a reload. The defaults (all statuses, no text, newest first) are not written to the address.
/// Everything here works on the list the panel has already loaded.
/// </summary>
public sealed record WorkOrderListQuery(WorkOrderStatus? Status = null, string Text = "", string Column = "created", bool Descending = true)
{
    public const string DefaultColumn = "created"; // the default of Column above

    public static readonly IReadOnlyList<string> Columns = ["lot", "product", "customer", "quantity", "status", "created", "expiry"];

    /// <summary>Reads the query string values; an unknown status or column falls back to the default instead of failing.</summary>
    public static WorkOrderListQuery From(string? status, string? text, string? sort, string? dir)
    {
        var column = Columns.Contains(sort ?? "") ? sort! : DefaultColumn;
        // The default direction of a column is what a click on its header would pick first: newest first for dates, otherwise ascending
        var descending = dir switch
        {
            "desc" => true,
            "asc" => false,
            _ => column == DefaultColumn
        };
        return new WorkOrderListQuery(
            Enum.TryParse<WorkOrderStatus>(status, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : null,
            text ?? "",
            column,
            descending);
    }

    /// <summary>The text without the spaces around it; the text itself is kept as typed so that a space between two words survives the round trip through the address.</summary>
    private string Term => Text.Trim();

    public bool IsFiltered => Status is not null || Term.Length > 0;

    /// <summary>The query string parameters for this state; a default value is null, which removes the parameter from the address.</summary>
    public IReadOnlyDictionary<string, object?> ToParameters() => new Dictionary<string, object?>
    {
        ["status"] = Status?.ToString(),
        ["q"] = Term.Length > 0 ? Text : null,
        ["sort"] = Column == DefaultColumn && Descending ? null : Column,
        ["dir"] = Column == DefaultColumn && Descending ? null : Descending ? "desc" : "asc"
    };

    /// <summary>The orders that match, case-insensitively on lot, product name, GTIN and customer name.</summary>
    public IEnumerable<WorkOrderDto> Filter(IEnumerable<WorkOrderDto> orders, Func<WorkOrderDto, string?> customerOf) =>
        orders.Where(o => (Status is null || o.Status == Status)
            && (Term.Length == 0
                || Contains(o.LotNumber) || Contains(o.ProductName) || Contains(o.GTIN) || Contains(customerOf(o))));

    private bool Contains(string? value) => value?.Contains(Term, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>"41 work orders, 3 in progress", or "12 of 41 work orders, 2 in progress" while a filter hides some.</summary>
    public static string CountLine(int shown, int total, int inProgress)
    {
        var noun = total == 1 ? "work order" : "work orders";
        var head = shown == total ? $"{total} {noun}" : $"{shown} of {total} {noun}";
        return inProgress > 0 ? $"{head}, {inProgress} in progress" : head;
    }
}
