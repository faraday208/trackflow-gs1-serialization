using System.Net;
using System.Text.Json;

namespace Trackflow.Shared.Http;

/// <summary>
/// Turns a non-success HTTP answer of the Trackflow API into an <see cref="ApiException"/>. Kept free of any UI or
/// client dependency so it can be tested on its own.
/// </summary>
public static class ApiErrorReader
{
    /// <summary>Does nothing for a success status; otherwise throws the <see cref="ApiException"/> of the answer.</summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        if (response.IsSuccessStatusCode)
            return;

        throw await ToExceptionAsync(response, cancellationToken);
    }

    /// <summary>
    /// Reads the problem+json body of an error answer. A body that is not JSON (an HTML page of a proxy, plain text),
    /// is empty, or is JSON of another shape gives an exception with the status and no detail.
    /// </summary>
    public static async Task<ApiException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        string? title = null, detail = null;
        IReadOnlyDictionary<string, string[]>? errors = null;

        try
        {
            var body = response.Content is null ? "" : await response.Content.ReadAsStringAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(body))
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = document.RootElement;
                    title = ReadString(root, "title");
                    detail = ReadString(root, "detail");
                    errors = ReadErrors(root);
                }
            }
        }
        catch (JsonException)
        {
            // Not JSON: the status alone describes the error
        }

        return new ApiException(response.StatusCode, title, detail, errors);
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Dictionary<string, string[]>? ReadErrors(JsonElement root)
    {
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
            return null;

        var result = new Dictionary<string, string[]>();
        foreach (var field in errors.EnumerateObject())
        {
            var messages = field.Value.ValueKind switch
            {
                JsonValueKind.Array => field.Value.EnumerateArray()
                    .Where(m => m.ValueKind == JsonValueKind.String).Select(m => m.GetString()!).ToArray(),
                JsonValueKind.String => [field.Value.GetString()!],
                _ => []
            };
            if (messages.Length > 0)
                result[field.Name] = messages;
        }
        return result;
    }
}
