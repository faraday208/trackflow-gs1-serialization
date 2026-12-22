using System.IO.Compression;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Trackflow.API.Authentication;
using Trackflow.API.Demo;
using Trackflow.API.Hosting;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);

// Configuration sections (every one is optional; the defaults leave the behaviour unchanged)
T Bind<T>(string section) where T : new() => builder.Configuration.GetSection(section).Get<T>() ?? new T();

var databaseOptions = Bind<DatabaseOptions>(DatabaseOptions.SectionName);
var demoOptions = Bind<DemoOptions>(DemoOptions.SectionName);
var rateLimitOptions = Bind<RateLimitOptions>(RateLimitOptions.SectionName);
var proxyOptions = Bind<ProxyOptions>(ProxyOptions.SectionName);
var limitsOptions = Bind<LimitsOptions>(LimitsOptions.SectionName);
databaseOptions.Validate();
demoOptions.Validate();
rateLimitOptions.Validate();
proxyOptions.Validate();
limitsOptions.Validate();

// Database: SQL Server (default) or SQLite
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddTrackflowDatabase(connectionString, databaseOptions);

if (limitsOptions.MaxRequestBodyBytes is { } maxBody)
{
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = maxBody);
    builder.Services.AddExceptionHandler<RequestRejectedExceptionHandler>(); // an oversized body answers 413, not 500
}

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton(limitsOptions.ToWorkOrderLimits());
builder.Services.AddTrackflowForwardedHeaders(proxyOptions);
builder.Services.AddTrackflowRateLimiting(rateLimitOptions);

// Response compression for the API's data: a 2,000-unit work order detail is about 430 KB of JSON and compresses to a few percent of that.
// It is enabled for HTTPS too, which the framework leaves off by default because of BREACH (an attacker who can make the server reflect
// chosen text next to a secret in the same compressed response can recover the secret from the size). That does not apply here: no
// response carries a token or other secret, the API key only travels in a request header and never appears in a body, there are no
// cookies or anti-forgery tokens, and the endpoints are read-only data that any visitor of the demo may fetch anyway. Only data and
// error bodies are listed; the panel's static files are not (the Blazor files are already stored compressed and are served with their
// own Content-Encoding, which the middleware never compresses a second time).
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ["application/json", "application/problem+json", "image/svg+xml"];
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

if (demoOptions.Enabled)
{
    builder.Services.AddSingleton(databaseOptions);
    builder.Services.AddSingleton(demoOptions);
    builder.Services.AddSingleton<DemoResetGate>();
    builder.Services.AddSingleton<DemoSeeder>();
    builder.Services.AddSingleton<IDemoReset, DemoDatabaseReset>();
    builder.Services.AddHostedService<DemoResetService>();
}

// Services
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<WorkOrderService>();
builder.Services.AddScoped<EpcisExportService>();
builder.Services.AddScoped<AggregationService>();
builder.Services.AddScoped<TraceService>();
builder.Services.AddScoped<StatsService>();
builder.Services.AddScoped<GS1Service>();
builder.Services.AddSingleton<GS1DataMatrixGenerator>();
builder.Services.AddSingleton<GS1Parser>();
builder.Services.AddScoped<DataMatrixService>();
builder.Services.AddScoped<PrinterService>();
builder.Services.AddScoped<CameraService>();
builder.Services.AddScoped<PLCService>();

// API key authentication: a single shared key protects every endpoint that writes (see ApiKeyAuthorizationHandler)
builder.Services.AddOptions<ApiKeyOptions>().Bind(builder.Configuration.GetSection(ApiKeyOptions.SectionName));
builder.Services.AddSingleton<IValidateOptions<ApiKeyOptions>, ApiKeyOptionsValidator>();
builder.Services.AddSingleton<IAuthorizationHandler, ApiKeyAuthorizationHandler>();
var authentication = builder.Services.AddAuthentication(ApiKeyDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null);
// Demo operator sign-in (a session cookie next to the key; only in demo mode with an operator account configured) and the
// "operator" policy of the four workflow steps. The fallback policy (key-only writes) is built there too.
var operatorSignIn = new OperatorSignIn(demoOptions);
builder.Services.AddTrackflowAuthorization(authentication, operatorSignIn);

// Controllers
// NotFound/InvalidRequest/Conflict exceptions of the services -> 404/400/409, inside MVC so that they are not logged as unhandled
builder.Services.AddControllers(options => options.Filters.Add<ApplicationExceptionFilter>())
    .AddJsonOptions(options =>
    {
        // Enums are written and read as their member names ("Completed"); a number is rejected with a 400. Casing: the names as declared (PascalCase)
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    })
    .ConfigureApiBehaviorOptions(options =>
{
    // A request that cannot be bound or validated (malformed JSON, missing field) answers 400 problem details with an
    // "errors" map; the framework leaves "detail" empty, so it is filled in to keep one error shape across the API
    var defaultFactory = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
    {
        RequestBodyErrors.Normalize(context);
        var result = defaultFactory(context);
        if (result is ObjectResult { Value: ProblemDetails problem })
            problem.Detail ??= "The request is invalid. See 'errors' for the details.";
        return result;
    };
});

// A request that loses a concurrency race and exhausts its internal retries answers 409 instead of 500
builder.Services.AddProblemDetails(options =>
    // Responses without a body of their own (unmatched route, 405) get problem details with a detail like every other error
    options.CustomizeProblemDetails = context => context.ProblemDetails.Detail ??= context.ProblemDetails.Status switch
    {
        StatusCodes.Status404NotFound => "The requested resource was not found.",
        StatusCodes.Status405MethodNotAllowed => "The HTTP method is not allowed for this resource.",
        StatusCodes.Status500InternalServerError => "An unexpected error occurred.",
        _ => null // other statuses keep the detail their writer gives them (validation errors get theirs below)
    });
builder.Services.AddExceptionHandler<RequestAbortedExceptionHandler>(); // the client went away: 499, whatever the provider threw (first, so no other handler answers an abandoned request)
builder.Services.AddExceptionHandler<ConcurrencyConflictExceptionHandler>();
builder.Services.AddExceptionHandler<DatabaseBusyExceptionHandler>(); // SQLite "database is locked" -> 503

// Health Checks
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(
        name: "database",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["db", "sql", "ready"])
    .AddCheck("api", () => HealthCheckResult.Healthy("API is running"), tags: ["api", "ready"]);

// The OpenAPI generator reads the JSON settings of the minimal-API pipeline, not those of MVC: it needs the same
// string enums (MVC's are configured above), and integers are documented as integers (the framework default also allows numbers in quotes)
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});

// OpenAPI document (ASP.NET Core's built-in generator); Swagger UI only renders it
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "Trackflow API",
            Version = ApplicationVersion.Current,
            Description = demoOptions.Enabled ? DemoText.SwaggerDescription : "GS1 serialization and aggregation simulation API"
        };
        // No "servers": the document is read from the address it is served at, so behind a reverse proxy it never points at an internal address
        document.Servers = null;
        return Task.CompletedTask;
    });
    options.AddDocumentTransformer<ApiKeySecuritySchemeTransformer>();
    options.AddOperationTransformer<ApiKeyOperationTransformer>();
    options.AddDocumentTransformer<OperatorSignInDocumentTransformer>();
    options.AddOperationTransformer<OperatorOperationTransformer>();
    options.AddOperationTransformer<ProblemDetailsOpenApiTransformer>();
    options.AddSchemaTransformer<EnumOpenApiTransformer>();
});

var app = builder.Build();

// Reading the options validates them: outside Development the application refuses to start without an API key
if (!app.Services.GetRequiredService<IOptions<ApiKeyOptions>>().Value.IsConfigured)
{
    app.Logger.LogWarning(
        "Auth:ApiKey is not configured: authentication is DISABLED and every endpoint is open " +
        "(allowed in the Development environment only). Set Auth__ApiKey to protect the write endpoints.");
}

if (demoOptions.Operator.IsPartlyConfigured)
{
    app.Logger.LogWarning(
        "Demo:Operator needs both Email and Password: only one is set, so demo sign-in is NOT available.");
}

// Auto-migrate database (the migrations are written for SQL Server; any other provider, e.g. the SQLite
// database of the integration tests, gets its schema from the model instead)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsSqlServer())
    {
        // SQL Server may report healthy while the database is still recovering after a restart: wait and retry
        // instead of crashing (the connection string is never logged)
        new StartupRetry().Run(db.Database.Migrate, (attempt, e, delay) =>
            app.Logger.LogWarning(
                "Database migration failed (attempt {Attempt}, SQL error {SqlError}); retrying in {Delay} s: {Reason}",
                attempt, StartupRetry.FindSqlException(e)?.Number, delay.TotalSeconds, e.GetBaseException().Message));
    }
    else
    {
        if (databaseOptions.ResolveProvider() == DatabaseProvider.Sqlite)
            DatabaseSetup.EnsureSqliteDirectory(connectionString!); // the volume mount point can be empty on first start
        db.Database.EnsureCreated();
    }

    if (demoOptions.Enabled)
    {
        if (databaseOptions.ResolveProvider() == DatabaseProvider.SqlServer && !demoOptions.AllowResetOnSqlServer)
            app.Logger.LogWarning(
                "Demo mode is on with the SQL Server provider: the daily reset is DISABLED until " +
                "Demo:AllowResetOnSqlServer=true (it drops and recreates the database).");

        if (scope.ServiceProvider.GetRequiredService<DemoSeeder>().SeedIfEmptyAsync(db).GetAwaiter().GetResult())
            app.Logger.LogInformation("Demo mode: sample data created");
    }
}

// Client address, demo reset gate and rate limits come first: a rejected request costs as little as possible
app.UseTrackflowForwardedHeaders(proxyOptions);
// The panel's own files (HTML shell, WebAssembly runtime, CSS) are served before the demo gate and the rate limiter: they
// are cheap static answers, a page load fetches dozens of them (it would use up the per-address budget of the API
// calls the panel makes next), and during a demo reset the panel must still load so that it can say what is going on.
// Authentication and authorization come later in the pipeline and never see these requests.
// Routing runs first so that the panel's shell is only served for an address that matches no endpoint of the API.
app.UseRouting();
app.UseTrackflowPanel();
app.UseResponseCompression(); // after the panel's static files (they are stored compressed already), before everything that writes an API body
if (demoOptions.Enabled)
    app.UseMiddleware<DemoResetMiddleware>();
app.UseTrackflowRateLimiting(rateLimitOptions);

// Swagger UI (static files of Swashbuckle.AspNetCore.SwaggerUI) renders the built-in OpenAPI document
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Trackflow API v1");
    options.RoutePrefix = "swagger";
});

app.UseExceptionHandler();
// Right behind the exception handler and in front of routing's endpoints, authentication and authorization: gives every
// answer that has a 4xx/5xx status but no body (404 of an unmatched route or a failed {id:guid} constraint, 405, a
// bare 403) problem details through the ProblemDetails service. It only acts on responses that have neither a body
// nor a content type, so the writers that set their own body (401, 429, 503, 413, health checks, the controllers)
// are untouched, and it ignores the redirect of "/" and everything with a success status. The rate limiter, the demo
// gate and the forwarded headers sit before it and write complete responses themselves.
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapOpenApi("/swagger/{documentName}/swagger.json").AllowAnonymous();

// Health check endpoints: /health, /health/ready, /health/live
app.MapTrackflowHealthChecks();

app.Run();

// Lets the integration tests host the application (WebApplicationFactory<Program>)
public partial class Program;
