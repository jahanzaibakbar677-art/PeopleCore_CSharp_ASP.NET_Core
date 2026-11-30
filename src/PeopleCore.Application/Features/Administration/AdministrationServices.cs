using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Domain.Entities;

namespace PeopleCore.Application.Features.Administration;

public sealed record AuditLogDto(long Id, Guid? OrganizationId, Guid? ActorUserId, string? ActorEmail, string Action, string EntityType,
    string? EntityId, string? MetadataJson, string? IpAddress, DateTime TimestampUtc);

public sealed class AuditLogQuery : PageQuery
{
    public string? Action { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public Guid? ActorUserId { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
}

public sealed record SystemSettingDto(string Key, string Value, string? Description, DateTime? UpdatedAtUtc);

public sealed record UpsertSystemSettingRequest(string Value, string? Description);

public sealed class UpsertSystemSettingRequestValidator : AbstractValidator<UpsertSystemSettingRequest>
{
    public UpsertSystemSettingRequestValidator()
    {
        RuleFor(x => x.Value).NotNull().MaximumLength(4000);
        RuleFor(x => x.Description).MaximumLength(500);
    }
}

public interface IAuditLogQueryService
{
    Task<PagedResult<AuditLogDto>> ListAsync(AuditLogQuery query, CancellationToken ct);
}

/// <summary>Audit logs are not tenant entities (system events have no organization), so isolation is applied explicitly.</summary>
public sealed class AuditLogQueryService(IApplicationDbContext db, ICurrentUser currentUser) : IAuditLogQueryService
{
    public async Task<PagedResult<AuditLogDto>> ListAsync(AuditLogQuery query, CancellationToken ct)
    {
        var q = db.AuditLogs.AsNoTracking();
        if (!currentUser.IsSuperAdmin())
        {
            var org = currentUser.RequireOrganizationId();
            q = q.Where(a => a.OrganizationId == org);
        }
        else if (currentUser.OrganizationId is { } selected)
        {
            q = q.Where(a => a.OrganizationId == selected);
        }
        if (!string.IsNullOrWhiteSpace(query.Action)) q = q.Where(a => a.Action.StartsWith(query.Action));
        if (!string.IsNullOrWhiteSpace(query.EntityType)) q = q.Where(a => a.EntityType == query.EntityType);
        if (!string.IsNullOrWhiteSpace(query.EntityId)) q = q.Where(a => a.EntityId == query.EntityId);
        if (query.ActorUserId.HasValue) q = q.Where(a => a.ActorUserId == query.ActorUserId);
        if (query.FromUtc.HasValue) q = q.Where(a => a.TimestampUtc >= query.FromUtc);
        if (query.ToUtc.HasValue) q = q.Where(a => a.TimestampUtc <= query.ToUtc);

        return await q.OrderByDescending(a => a.Id)
            .Select(a => new AuditLogDto(a.Id, a.OrganizationId, a.ActorUserId, a.ActorEmail, a.Action, a.EntityType, a.EntityId,
                a.MetadataJson, a.IpAddress, a.TimestampUtc))
            .ToPagedResultAsync(query.Page, query.PageSize, ct);
    }
}

public interface ISystemSettingsService
{
    Task<IReadOnlyList<SystemSettingDto>> ListAsync(CancellationToken ct);
    Task<SystemSettingDto> UpsertAsync(string key, UpsertSystemSettingRequest request, CancellationToken ct);
}

public sealed class SystemSettingsService(IApplicationDbContext db, IAuditService audit) : ISystemSettingsService
{
    public async Task<IReadOnlyList<SystemSettingDto>> ListAsync(CancellationToken ct) =>
        await db.SystemSettings.AsNoTracking().OrderBy(s => s.Key)
            .Select(s => new SystemSettingDto(s.Key, s.Value, s.Description, s.UpdatedAtUtc)).ToListAsync(ct);

    public async Task<SystemSettingDto> UpsertAsync(string key, UpsertSystemSettingRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100)
            throw new Common.Exceptions.AppValidationException("key", "Key must be 1-100 characters.");
        var setting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            setting = new SystemSetting { Key = key };
            db.SystemSettings.Add(setting);
        }
        setting.Value = request.Value;
        setting.Description = request.Description ?? setting.Description;
        audit.Record("system.setting_changed", nameof(SystemSetting), key, new { key });
        await db.SaveChangesAsync(ct);
        return new SystemSettingDto(setting.Key, setting.Value, setting.Description, setting.UpdatedAtUtc);
    }
}
