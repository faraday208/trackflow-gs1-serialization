using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Trackflow.API.Hosting;

/// <summary>
/// Error responses are served as <c>application/problem+json</c>, but ApiExplorer lists the formatter defaults
/// (<c>text/plain</c>, <c>application/json</c>, <c>text/json</c>, or the media type of a <c>[Produces]</c> attribute)
/// for a <see cref="ProblemDetails"/> body. Replaces them so the OpenAPI document states the real media type.
/// </summary>
public sealed class ProblemDetailsOpenApiTransformer : IOpenApiOperationTransformer
{
    private const string ProblemMediaType = "application/problem+json";

    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (operation.Responses is null)
            return Task.CompletedTask;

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

        return Task.CompletedTask;
    }
}
