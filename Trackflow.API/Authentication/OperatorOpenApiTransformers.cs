using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Trackflow.Shared.Http;

namespace Trackflow.API.Authentication;

/// <summary>
/// Keeps the OpenAPI document in step with the deployment: without demo sign-in the <c>/api/auth</c> endpoints (which answer 404
/// there) are left out; with it the session cookie is declared as a second way to authenticate the operator endpoints.
/// </summary>
public sealed class OperatorSignInDocumentTransformer : IOpenApiDocumentTransformer
{
    public const string SchemeName = "OperatorSession";

    private readonly OperatorSignIn _signIn;

    public OperatorSignInDocumentTransformer(OperatorSignIn signIn) => _signIn = signIn;

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        if (!_signIn.Available)
        {
            foreach (var path in document.Paths.Keys.Where(p => p.StartsWith("/api/auth", StringComparison.OrdinalIgnoreCase)).ToList())
                document.Paths.Remove(path);
            return Task.CompletedTask;
        }

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = OperatorDefaults.CookieName,
            Description = $"Session of the demo operator (POST /api/auth/login). Requests that use it must also send {PanelRequest.HeaderName}: {PanelRequest.HeaderValue}."
        };
        return Task.CompletedTask;
    }
}

/// <summary>Marks the operations of the "operator" policy (key OR signed-in operator) as accepting the session cookie as well.</summary>
public sealed class OperatorOperationTransformer : IOpenApiOperationTransformer
{
    private readonly OperatorSignIn _signIn;

    public OperatorOperationTransformer(OperatorSignIn signIn) => _signIn = signIn;

    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var operatorPolicy = context.Description.ActionDescriptor.EndpointMetadata
            .OfType<IAuthorizeData>().Any(a => a.Policy == OperatorDefaults.Policy);
        if (!_signIn.Available || !operatorPolicy)
            return Task.CompletedTask;

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(OperatorSignInDocumentTransformer.SchemeName, context.Document)] = []
        });
        return Task.CompletedTask;
    }
}
