using System.Globalization;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Http;

namespace Trackflow.Web.Model;

/// <summary>
/// The "new work order" form: the text of every field as typed, the checks that mirror what the API enforces (so that most
/// mistakes are caught before a request), and the mapping of the API's own complaints back to fields.
/// Keys of the error dictionaries are the property names of <see cref="CreateWorkOrderDto"/>.
/// </summary>
public sealed class NewWorkOrderForm
{
    public const string ProductId = nameof(CreateWorkOrderDto.ProductId);
    public const string LotNumber = nameof(CreateWorkOrderDto.LotNumber);
    public const string Quantity = nameof(CreateWorkOrderDto.Quantity);
    public const string ExpiryDate = nameof(CreateWorkOrderDto.ExpiryDate);
    public const string SerialStart = nameof(CreateWorkOrderDto.SerialStart);
    public const string BoxCapacity = nameof(CreateWorkOrderDto.BoxCapacity);
    public const string PalletCapacity = nameof(CreateWorkOrderDto.PalletCapacity);

    /// <summary>The fields in the order they appear on the screen (the first one with an error gets the focus).</summary>
    public static readonly IReadOnlyList<string> Fields = [ProductId, LotNumber, Quantity, ExpiryDate, SerialStart, BoxCapacity, PalletCapacity];

    /// <summary>GS1 Application Identifier (10) holds at most 20 characters.</summary>
    public const int MaxLotLength = 20;

    /// <summary>The API's built-in largest work order; a deployment can allow fewer and says so when it refuses.</summary>
    public const int MaxQuantity = 10_000;

    public string ProductIdText { get; set; } = "";
    public string Lot { get; set; } = "";
    public string QuantityText { get; set; } = "24";
    public string ExpiryText { get; set; } = "";
    public string SerialStartText { get; set; } = "1";
    public string BoxCapacityText { get; set; } = "6";
    public string PalletCapacityText { get; set; } = "4";

    /// <summary>Checks every field; the result holds one message per field that is wrong (empty when the form can be sent).</summary>
    public Dictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (!Guid.TryParse(ProductIdText, out _))
            errors[ProductId] = "Choose a product.";

        var lot = Lot.Trim();
        if (lot.Length == 0)
            errors[LotNumber] = "Enter a lot number.";
        else if (lot.Length > MaxLotLength)
            errors[LotNumber] = $"A lot number has at most {MaxLotLength} characters (GS1 AI 10).";

        var quantityOk = TryInt(QuantityText, out var quantity);
        if (!quantityOk || quantity < 1 || quantity > MaxQuantity)
            errors[Quantity] = $"Enter a whole number from 1 to {MaxQuantity:N0}.";

        if (!TryDate(ExpiryText, out _))
            errors[ExpiryDate] = "Enter an expiry date.";

        if (!TryInt(SerialStartText, out var start) || start < 0)
            errors[SerialStart] = "Enter a whole number, 0 or more.";
        else if (quantityOk && quantity >= 1 && (long)start + quantity - 1 > int.MaxValue)
            errors[SerialStart] = "This start plus the quantity is beyond the largest serial number.";

        if (!TryInt(BoxCapacityText, out var box) || box < 1)
            errors[BoxCapacity] = "Enter a whole number, 1 or more.";
        if (!TryInt(PalletCapacityText, out var pallet) || pallet < 1)
            errors[PalletCapacity] = "Enter a whole number, 1 or more.";

        return errors;
    }

    /// <summary>The request for a form that <see cref="Validate"/> accepted.</summary>
    public CreateWorkOrderDto ToDto()
    {
        TryInt(QuantityText, out var quantity);
        TryInt(SerialStartText, out var start);
        TryInt(BoxCapacityText, out var box);
        TryInt(PalletCapacityText, out var pallet);
        TryDate(ExpiryText, out var expiry);
        return new CreateWorkOrderDto
        {
            ProductId = Guid.Parse(ProductIdText),
            LotNumber = Lot.Trim(),
            Quantity = quantity,
            ExpiryDate = expiry,
            SerialStart = start,
            BoxCapacity = box,
            PalletCapacity = pallet
        };
    }

    /// <summary>
    /// Sorts what the API said about a refused request onto fields. Model-binding problems arrive as an <c>errors</c> map
    /// (<c>$.expiryDate</c>, <c>LotNumber</c>); the services' own refusals arrive as one sentence that starts with the field
    /// ("Quantity must be at most 200", "Serial range ... overlaps ..."). What belongs to no field is returned as the general message.
    /// </summary>
    public static (Dictionary<string, string> Fields, string? General) Sort(ApiException e)
    {
        var fields = new Dictionary<string, string>();

        foreach (var (key, messages) in e.Errors)
        {
            var name = Fields.FirstOrDefault(f => string.Equals(f, key.TrimStart('$', '.'), StringComparison.OrdinalIgnoreCase));
            if (name is not null)
                fields[name] = string.Join(" ", messages);
        }
        if (fields.Count > 0)
            return (fields, null);

        var detail = e.Detail ?? e.Message;
        var field = detail switch
        {
            _ when detail.StartsWith("Quantity", StringComparison.Ordinal) => Quantity,
            _ when detail.StartsWith("Box capacity", StringComparison.Ordinal) => BoxCapacity,
            _ when detail.StartsWith("Pallet capacity", StringComparison.Ordinal) => PalletCapacity,
            _ when detail.StartsWith("Serial start", StringComparison.Ordinal) => SerialStart,
            _ when detail.StartsWith("Serial range", StringComparison.Ordinal) => SerialStart,
            _ when detail.StartsWith("Lot number", StringComparison.Ordinal) => LotNumber,
            _ when detail.StartsWith("Product not found", StringComparison.Ordinal) => ProductId,
            _ => null
        };
        if (field is null)
            return (fields, LoadFailure.From(e).Message);

        fields[field] = detail;
        return (fields, null);
    }

    private static bool TryInt(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private static bool TryDate(string text, out DateOnly value) =>
        DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
}
