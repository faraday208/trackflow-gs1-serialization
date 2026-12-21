using System.Net;
using Trackflow.Shared.Http;

namespace Trackflow.Web.Model;

/// <summary><see cref="Rejected"/>: the API refused the request itself (400), e.g. a code that is not a code; the message says why.</summary>
public enum LoadFailureKind { NotFound, Rejected, Unavailable, Unreachable, Other }

/// <summary>What went wrong with a request, in the terms a page needs to choose its message.</summary>
public sealed record LoadFailure(LoadFailureKind Kind, string Message)
{
    public static LoadFailure From(Exception exception) => exception switch
    {
        ApiException { StatusCode: HttpStatusCode.NotFound } e => new(LoadFailureKind.NotFound, e.Message),
        ApiException { StatusCode: HttpStatusCode.BadRequest } e => new(LoadFailureKind.Rejected, e.Message),
        ApiException { StatusCode: HttpStatusCode.ServiceUnavailable } e => new(LoadFailureKind.Unavailable,
            "The API is briefly unavailable. The demo data is reset every day; this usually passes within seconds."),
        ApiException { StatusCode: >= HttpStatusCode.InternalServerError } e => new(LoadFailureKind.Unavailable,
            $"The API reported a server error ({(int)e.StatusCode}). {e.Message}"),
        ApiException e => new(LoadFailureKind.Other, e.Message),
        HttpRequestException => new(LoadFailureKind.Unreachable, "The API could not be reached. Check the connection and retry."),
        _ => new(LoadFailureKind.Other, "Something unexpected went wrong while loading this page.")
    };
}
