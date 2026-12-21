using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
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
builder.Services.AddScoped<AggregationService>();
builder.Services.AddScoped<GS1Service>();
builder.Services.AddSingleton<GS1DataMatrixGenerator>();
builder.Services.AddSingleton<GS1Parser>();
builder.Services.AddScoped<DataMatrixService>();
builder.Services.AddScoped<PrinterService>();
builder.Services.AddScoped<CameraService>();
builder.Services.AddScoped<PLCService>();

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
});

var app = builder.Build();

// Auto-migrate database
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

// Swagger
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Trackflow API v1");
    options.RoutePrefix = "swagger";
});

app.UseExceptionHandler();
app.UseHttpsRedirection();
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
