using Microsoft.Extensions.Options;

namespace Trackflow.API.Authentication;

/// <summary>Shared API key for the write endpoints (configuration section <c>Auth</c>, env var <c>Auth__ApiKey</c>).</summary>
public sealed class ApiKeyOptions
{
    public const string SectionName = "Auth";

    /// <summary>The expected key. Empty means "not configured".</summary>
    public string? ApiKey { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// Fails closed: without a key the application only starts in the Development environment
/// (where authentication is then disabled). The check runs when the options are first read.
/// </summary>
public sealed class ApiKeyOptionsValidator : IValidateOptions<ApiKeyOptions>
{
    private readonly IHostEnvironment _environment;

    public ApiKeyOptionsValidator(IHostEnvironment environment)
    {
        _environment = environment;
    }

    public ValidateOptionsResult Validate(string? name, ApiKeyOptions options)
    {
        if (options.IsConfigured || _environment.IsDevelopment())
            return ValidateOptionsResult.Success;

        return ValidateOptionsResult.Fail(
            $"Auth:ApiKey is not configured. Outside the Development environment (current: {_environment.EnvironmentName}) " +
            "the API refuses to start without an API key. Supply it via the Auth__ApiKey environment variable " +
            "(Docker Compose: TRACKFLOW_API_KEY in .env) or user-secrets.");
    }
}
