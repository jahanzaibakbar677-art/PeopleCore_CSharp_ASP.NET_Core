using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using PeopleCore.API.Extensions;
using PeopleCore.API.Middleware;
using PeopleCore.Application;
using PeopleCore.Infrastructure;
using PeopleCore.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Structured logging: JSON in containers/production, readable console locally.
builder.Logging.ClearProviders();
if (builder.Environment.IsDevelopment())
    builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
else
    builder.Logging.AddJsonConsole(o => { o.IncludeScopes = true; o.UseUtcTimestamp = true; });

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration)
    .AddApiServices(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
if (!app.Environment.IsDevelopment()) app.UseHsts();

if (app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
{
    app.UseSwagger();
    app.UseSwaggerUI(o =>
    {
        o.SwaggerEndpoint("/swagger/v1/swagger.json", "PeopleCore API v1");
        o.DocumentTitle = "PeopleCore API";
    });
}

app.UseCors(ApiServiceExtensions.CorsPolicy);
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = c => c.Tags.Contains("ready"),
    ResponseWriter = async (ctx, report) =>
    {
        ctx.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(ctx.Response.Body, new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString(), e.Value.Description })
        });
    }
}).AllowAnonymous();

await InitializeDatabaseWithRetryAsync(app);
await app.RunAsync();

// SQL Server in Docker can take a while to accept connections; retry startup initialization a few times.
static async Task InitializeDatabaseWithRetryAsync(WebApplication app)
{
    var logger = app.Logger;
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            await app.Services.InitializeDatabaseAsync();
            return;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning(ex, "Database initialization attempt {Attempt} failed; retrying in 5 s", attempt);
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
    }
}

/// <summary>Exposed for WebApplicationFactory-based integration tests.</summary>
public partial class Program { }