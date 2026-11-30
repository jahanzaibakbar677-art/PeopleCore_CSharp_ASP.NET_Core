using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace PeopleCore.Infrastructure.Caching;

public sealed record RedisConnectionInfo(string ConnectionString);

/// <summary>Pings Redis. Reports Degraded (not Unhealthy) because the API still works without its cache.</summary>
public sealed class RedisHealthCheck(RedisConnectionInfo info) : IHealthCheck, IDisposable
{
    private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() =>
    {
        var options = ConfigurationOptions.Parse(info.ConnectionString);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 3000;
        return ConnectionMultiplexer.ConnectAsync(options);
    });

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var mux = await _connection.Value;
            var latency = await mux.GetDatabase().PingAsync();
            return HealthCheckResult.Healthy($"Redis ping {latency.TotalMilliseconds:F1} ms");
        }
        catch (Exception ex)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, "Redis unreachable", ex);
        }
    }

    public void Dispose()
    {
        if (_connection.IsValueCreated && _connection.Value.IsCompletedSuccessfully) _connection.Value.Result.Dispose();
    }
}
