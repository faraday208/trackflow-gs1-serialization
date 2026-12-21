using Microsoft.AspNetCore.Mvc;

namespace Trackflow.API.Controllers;

/// <summary>
/// Documents an error response of an action: the body is RFC 7807 problem details (the API-wide error contract,
/// written by <c>ApplicationExceptionFilter</c>). ApiExplorer lists the JSON formatter's default media types for it;
/// <see cref="Trackflow.API.Hosting.ProblemDetailsOpenApiTransformer"/> corrects them to <c>application/problem+json</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
public sealed class ProblemResponseAttribute : ProducesResponseTypeAttribute
{
    public ProblemResponseAttribute(int statusCode)
        : base(typeof(ProblemDetails), statusCode)
    {
    }
}
