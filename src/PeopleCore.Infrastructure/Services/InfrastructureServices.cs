using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;
using PeopleCore.Infrastructure.Persistence;

namespace PeopleCore.Infrastructure.Services;

/// <summary>Adds audit rows to the same DbContext so they commit atomically with the audited change.</summary>
public sealed class AuditService(AppDbContext db, ICurrentUser currentUser, TimeProvider clock) : IAuditService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // Defence in depth: metadata keys that must never be persisted even if a caller passes them by mistake.
    private static readonly string[] ForbiddenKeys =
        ["password", "token", "refreshToken", "accessToken", "salary", "basicSalary", "netSalary", "grossSalary", "amount"];

    public void Record(string action, string entityType, object? entityId, object? metadata = null, Guid? organizationId = null)
    {
        db.AuditLogs.Add(new AuditLog
        {
            OrganizationId = organizationId ?? currentUser.OrganizationId,
            ActorUserId = currentUser.UserId,
            ActorEmail = currentUser.IsSystem ? "system" : currentUser.Email,
            Action = action,
            EntityType = entityType,
            EntityId = entityId?.ToString(),
            MetadataJson = Serialize(metadata),
            IpAddress = currentUser.IpAddress,
            TimestampUtc = clock.GetUtcNow().UtcDateTime
        });
    }

    internal static string? Serialize(object? metadata)
    {
        if (metadata is null) return null;
        var element = JsonSerializer.SerializeToElement(metadata, JsonOptions);
        if (element.ValueKind != JsonValueKind.Object) return element.GetRawText();
        var safe = new Dictionary<string, JsonElement>();
        foreach (var prop in element.EnumerateObject())
        {
            if (ForbiddenKeys.Any(k => prop.Name.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;
            safe[prop.Name] = prop.Value;
        }
        return JsonSerializer.Serialize(safe, JsonOptions);
    }
}

/// <summary>JSON-over-IDistributedCache implementation. Backed by Redis when configured, otherwise in-memory.
/// Cache failures never break requests: they are logged and the factory result is used.</summary>
public sealed class DistributedCacheService(IDistributedCache cache, ILogger<DistributedCacheService> logger) : ICacheService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public async Task<T?> GetAsync<T>(string key, CancellationToken ct = default)
    {
        try
        {
            var bytes = await cache.GetAsync(key, ct);
            return bytes is null ? default : JsonSerializer.Deserialize<T>(bytes, JsonOptions);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cache read failed for {CacheKey}", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct = default)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            await cache.SetAsync(key, bytes, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cache write failed for {CacheKey}", key);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken ct = default)
    {
        try
        {
            await cache.RemoveAsync(key, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cache invalidation failed for {CacheKey}", key);
        }
    }

    public async Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan ttl, CancellationToken ct = default)
    {
        var cached = await GetAsync<T>(key, ct);
        if (cached is not null) return cached;
        var value = await factory(ct);
        if (value is not null) await SetAsync(key, value, ttl, ct);
        return value;
    }
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public string FromAddress { get; set; } = "no-reply@peoplecore.local";
    /// <summary>If set, each email is also written as a .eml file to this folder (development "pickup directory").</summary>
    public string? PickupDirectory { get; set; }
}

/// <summary>Development email sender: no paid provider required. Logs the email (without body) and optionally
/// writes it to a pickup directory so password-setup links can be inspected locally.</summary>
public sealed class DevelopmentEmailSender(IOptions<EmailOptions> options, ILogger<DevelopmentEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        var opts = options.Value;
        logger.LogInformation("Email queued to {Recipient} with subject {Subject}", to, subject);
        if (string.IsNullOrWhiteSpace(opts.PickupDirectory)) return;

        try
        {
            Directory.CreateDirectory(opts.PickupDirectory);
            var file = Path.Combine(opts.PickupDirectory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.eml");
            var content = $"From: {opts.FromAddress}\r\nTo: {to}\r\nSubject: {subject}\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}\r\n";
            await File.WriteAllTextAsync(file, content, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A development mail drop must never break a business operation.
            logger.LogWarning(ex, "Could not write email to pickup directory {Directory}", opts.PickupDirectory);
        }
    }
}
