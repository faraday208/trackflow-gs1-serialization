using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Trackflow.API.Hosting;

/// <summary>
/// Enums travel as their member names (see the JSON options in Program.cs). The generator lists the names under
/// <c>enum</c> but leaves out <c>type</c>; this states <c>type: string</c> so that clients do not have to guess.
/// </summary>
public sealed class EnumOpenApiTransformer : IOpenApiSchemaTransformer
{
    public Task TransformAsync(OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.JsonTypeInfo.Type.IsEnum && schema.Enum is { Count: > 0 } && schema.Type is null)
            schema.Type = JsonSchemaType.String;

        return Task.CompletedTask;
    }
}
