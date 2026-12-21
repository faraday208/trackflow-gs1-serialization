using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Trackflow.API.Hosting;

/// <summary>
/// Error responses are served as <c>application/problem+json</c>, but ApiExplorer lists the formatter defaults
/// (<c>text/plain</c>, <c>application/json</c>, <c>text/json</c>) for a <see cref="ProblemDetails"/> body.
/// Replaces them so the Swagger document states the real media type.
/// </summary>
public sealed class ProblemDetailsSwaggerFilter : IOperationFilter
{
    private const string ProblemMediaType = "application/problem+json";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (operation.Responses is null)
            return;

        foreach (var response in operation.Responses.Values)
        {
            if (response.Content is null)
                continue;

            var problem = response.Content.Values.FirstOrDefault(
                media => media.Schema is OpenApiSchemaReference { Reference.Id: nameof(ProblemDetails) });
            if (problem is null)
                continue;

            response.Content.Clear();
            response.Content[ProblemMediaType] = problem;
        }
    }
}
