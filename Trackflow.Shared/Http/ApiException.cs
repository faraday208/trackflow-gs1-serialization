using System.Net;
using System.Text;

namespace Trackflow.Shared.Http;

/// <summary>
/// An error answer of the Trackflow API. The API answers every error as RFC 7807 <c>application/problem+json</c>
/// (<c>title</c>, <c>status</c>, <c>detail</c>, and for validation errors an <c>errors</c> map of field to messages);
/// this exception carries those parts. <see cref="Exception.Message"/> is ready to show to a user: the server's detail,
/// followed by one line per field error.
/// </summary>
public sealed class ApiException : Exception
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    public ApiException(HttpStatusCode statusCode, string? title, string? detail, IReadOnlyDictionary<string, string[]>? errors = null)
        : base(BuildMessage(statusCode, title, detail, errors))
    {
        StatusCode = statusCode;
        Title = title;
        Detail = detail;
        Errors = errors ?? NoErrors;
    }

    /// <summary>The HTTP status of the answer.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>The problem <c>title</c>, or <c>null</c> when the answer carried none.</summary>
    public string? Title { get; }

    /// <summary>The problem <c>detail</c>, or <c>null</c> when the answer carried none.</summary>
    public string? Detail { get; }

    /// <summary>Field errors of a validation problem (<c>errors</c>); empty when there are none.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    private static string BuildMessage(HttpStatusCode statusCode, string? title, string? detail, IReadOnlyDictionary<string, string[]>? errors)
    {
        var text = !string.IsNullOrWhiteSpace(detail) ? detail!.Trim()
            : !string.IsNullOrWhiteSpace(title) ? title!.Trim()
            : Fallback(statusCode);

        if (errors is null || errors.Count == 0)
            return text;

        var builder = new StringBuilder(text);
        foreach (var (field, messages) in errors)
            foreach (var message in messages)
                builder.Append("\n- ").Append(string.IsNullOrEmpty(field) ? message : $"{field}: {message}");
        return builder.ToString();
    }

    private static string Fallback(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized => "The API key is missing or invalid (401 Unauthorized).",
        _ => $"The server answered {(int)statusCode} {statusCode}."
    };
}
