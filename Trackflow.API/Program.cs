using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Trackflow.API.Authentication;
using Trackflow.Application.GS1;
using Trackflow.Application.Services;
using Trackflow.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);

// Database
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection is not configured. " +
        "Supply it via the ConnectionStrings__DefaultConnection environment variable or user-secrets.");
}

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(connectionString));

// Services
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<WorkOrderService>();
builder.Services.AddScoped<EpcisExportService>();
builder.Services.AddScoped<AggregationService>();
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
builder.Services.AddAuthentication(ApiKeyDefaults.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null);
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder(ApiKeyDefaults.Scheme)
        .AddRequirements(new ApiKeyRequirement())
        .Build());

// Controllers
builder.Services.AddControllers();

// A request that loses a concurrency race and exhausts its internal retries answers 409 instead of 500
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<Trackflow.API.ConcurrencyConflictExceptionHandler>();

// Health Checks
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(
        name: "database",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["db", "sql", "ready"])
    .AddCheck("api", () => HealthCheckResult.Healthy("API is running"), tags: ["api", "ready"]);

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Trackflow API",
        Version = "v1",
        Description = "GS1 serialization and aggregation simulation API"
    });

    var xmlFile = $"{System.Reflection.Assembly.GetExecutingAssembly().GetName().Name}.xml";
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, xmlFile));

    options.AddSecurityDefinition(ApiKeyDefaults.Scheme, new Microsoft.OpenApi.Models.OpenApiSecurityScheme
    {
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Name = ApiKeyDefaults.HeaderName,
        Description = "Shared API key, required by every endpoint that writes."
    });
    options.OperationFilter<ApiKeySwaggerFilter>();
});

var app = builder.Build();

// Reading the options validates them: outside Development the application refuses to start without an API key
if (!app.Services.GetRequiredService<IOptions<ApiKeyOptions>>().Value.IsConfigured)
{
    app.Logger.LogWarning(
        "Auth:ApiKey is not configured: authentication is DISABLED and every endpoint is open " +
        "(allowed in the Development environment only). Set Auth__ApiKey to protect the write endpoints.");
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
        db.Database.EnsureCreated();
}

// Swagger
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Trackflow API v1");
    options.RoutePrefix = "swagger";
});

app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Health check endpoints
var healthCheckOptions = new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";

        var result = new
        {
            status = report.Status.ToString(),
            timestamp = DateTime.UtcNow,
            totalDuration = report.TotalDuration.TotalMilliseconds + "ms",
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                duration = e.Value.Duration.TotalMilliseconds + "ms",
                description = e.Value.Description,
                // Exception details stay in the server log; callers only learn that one occurred
                exception = e.Value.Exception is null ? null : "See server logs",
                tags = e.Value.Tags
            })
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));
    }
};

// /health - all checks
app.MapHealthChecks("/health", healthCheckOptions);

// /health/ready - only checks tagged "ready" (includes the database)
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = healthCheckOptions.ResponseWriter
});

// /health/live - API only (liveness probe)
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("api"),
    ResponseWriter = healthCheckOptions.ResponseWriter
});

app.Run();

// Lets the integration tests host the application (WebApplicationFactory<Program>)
public partial class Program;
