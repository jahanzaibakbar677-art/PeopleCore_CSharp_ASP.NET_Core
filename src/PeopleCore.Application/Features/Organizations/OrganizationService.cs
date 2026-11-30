using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.ValueObjects;

namespace PeopleCore.Application.Features.Organizations;

public sealed record OrganizationSettingsDto(
    string TimeZoneId, TimeOnly WorkdayStart, TimeOnly WorkdayEnd, int LateGraceMinutes, int EarlyDepartureGraceMinutes,
    string CurrencyCode, int StandardWorkingDaysPerMonth, bool DeductUnpaidLeaveInPayroll, int PolicyAcknowledgmentDays);

public sealed record OrganizationDto(
    Guid Id, string Name, string Code, string? Industry, string? ContactEmail, string? Address, bool IsActive,
    OrganizationSettingsDto Settings, DateTime CreatedAtUtc);

public sealed record CreateOrganizationRequest(
    string Name, string Code, string? Industry, string? ContactEmail, string? Address,
    OrganizationSettingsDto? Settings, string? AdminEmail, string? AdminFullName);

public sealed record UpdateOrganizationRequest(string Name, string? Industry, string? ContactEmail, string? Address);

public sealed record AssignOrganizationAdminRequest(string Email, string FullName);

public sealed class OrganizationQuery : PageQuery
{
    public string? Search { get; set; }
    public bool? IsActive { get; set; }
}

public sealed class OrganizationSettingsDtoValidator : AbstractValidator<OrganizationSettingsDto>
{
    public OrganizationSettingsDtoValidator()
    {
        RuleFor(x => x.TimeZoneId).NotEmpty().Must(OrgClock.IsValidZone).WithMessage("Unknown time zone id.");
        RuleFor(x => x.WorkdayEnd).GreaterThan(x => x.WorkdayStart);
        RuleFor(x => x.LateGraceMinutes).InclusiveBetween(0, 240);
        RuleFor(x => x.EarlyDepartureGraceMinutes).InclusiveBetween(0, 240);
        RuleFor(x => x.CurrencyCode).NotEmpty().Length(3).Matches("^[A-Z]{3}$");
        RuleFor(x => x.StandardWorkingDaysPerMonth).InclusiveBetween(1, 31);
        RuleFor(x => x.PolicyAcknowledgmentDays).InclusiveBetween(1, 365);
    }
}

public sealed class CreateOrganizationRequestValidator : AbstractValidator<CreateOrganizationRequest>
{
    public CreateOrganizationRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Code).NotEmpty().MaximumLength(10).Matches("^[A-Z0-9]+$").WithMessage("Code must be upper-case letters/digits.");
        RuleFor(x => x.ContactEmail).EmailAddress().When(x => x.ContactEmail is not null);
        RuleFor(x => x.Settings!).SetValidator(new OrganizationSettingsDtoValidator()).When(x => x.Settings is not null);
        RuleFor(x => x.AdminEmail).EmailAddress().When(x => x.AdminEmail is not null);
        RuleFor(x => x.AdminFullName).NotEmpty().When(x => x.AdminEmail is not null);
    }
}

public sealed class UpdateOrganizationRequestValidator : AbstractValidator<UpdateOrganizationRequest>
{
    public UpdateOrganizationRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.ContactEmail).EmailAddress().When(x => x.ContactEmail is not null);
    }
}

public sealed class AssignOrganizationAdminRequestValidator : AbstractValidator<AssignOrganizationAdminRequest>
{
    public AssignOrganizationAdminRequestValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
    }
}

public interface IOrganizationService
{
    Task<OrganizationDto> CreateAsync(CreateOrganizationRequest request, CancellationToken ct);
    Task<PagedResult<OrganizationDto>> ListAsync(OrganizationQuery query, CancellationToken ct);
    Task<OrganizationDto> GetAsync(Guid id, CancellationToken ct);
    Task<OrganizationDto> UpdateAsync(Guid id, UpdateOrganizationRequest request, CancellationToken ct);
    Task<OrganizationDto> UpdateSettingsAsync(Guid id, OrganizationSettingsDto settings, CancellationToken ct);
    Task<OrganizationDto> SetActiveAsync(Guid id, bool active, CancellationToken ct);
    Task<Guid> AssignAdministratorAsync(Guid id, AssignOrganizationAdminRequest request, CancellationToken ct);
}

public sealed class OrganizationService(
    IApplicationDbContext db, ICurrentUser currentUser, IIdentityService identity, IAuditService audit, ICacheService cache)
    : IOrganizationService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);

    public async Task<OrganizationDto> CreateAsync(CreateOrganizationRequest request, CancellationToken ct)
    {
        var code = request.Code.Trim().ToUpperInvariant();
        if (await db.Organizations.AnyAsync(o => o.Code == code, ct))
            throw new ConflictException($"Organization code '{code}' is already in use.");

        var org = new Organization
        {
            Name = request.Name.Trim(),
            Code = code,
            Industry = request.Industry,
            ContactEmail = request.ContactEmail,
            Address = request.Address,
            Settings = request.Settings is null ? new OrganizationSettings() : ToSettings(request.Settings)
        };
        org.Settings.Validate();
        db.Organizations.Add(org);
        audit.Record("organization.created", nameof(Organization), org.Id, new { org.Name, org.Code }, org.Id);
        await db.SaveChangesAsync(ct);

        if (request.AdminEmail is not null)
            await AssignAdministratorAsync(org.Id, new AssignOrganizationAdminRequest(request.AdminEmail, request.AdminFullName!), ct);

        return ToDto(org);
    }

    public async Task<PagedResult<OrganizationDto>> ListAsync(OrganizationQuery query, CancellationToken ct)
    {
        var q = db.Organizations.AsNoTracking();
        if (!currentUser.IsSuperAdmin())
        {
            var orgId = currentUser.RequireOrganizationId();
            q = q.Where(o => o.Id == orgId);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
            q = q.Where(o => o.Name.Contains(query.Search) || o.Code.Contains(query.Search));
        if (query.IsActive.HasValue) q = q.Where(o => o.IsActive == query.IsActive.Value);

        var page = await q.OrderBy(o => o.Name).ToPagedResultAsync(query.Page, query.PageSize, ct);
        return new PagedResult<OrganizationDto>(page.Items.Select(ToDto).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<OrganizationDto> GetAsync(Guid id, CancellationToken ct)
    {
        EnsureCanAccess(id);
        return await cache.GetOrCreateAsync(CacheKeys.Organization(id), async token =>
        {
            var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, token)
                      ?? throw new NotFoundException(nameof(Organization), id);
            return ToDto(org);
        }, CacheTtl, ct);
    }

    public async Task<OrganizationDto> UpdateAsync(Guid id, UpdateOrganizationRequest request, CancellationToken ct)
    {
        var org = await LoadForWriteAsync(id, ct);
        org.Name = request.Name.Trim();
        org.Industry = request.Industry;
        org.ContactEmail = request.ContactEmail;
        org.Address = request.Address;
        audit.Record("organization.updated", nameof(Organization), id, new { org.Name }, id);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.Organization(id), ct);
        return ToDto(org);
    }

    public async Task<OrganizationDto> UpdateSettingsAsync(Guid id, OrganizationSettingsDto settings, CancellationToken ct)
    {
        var org = await LoadForWriteAsync(id, ct);
        var next = ToSettings(settings);
        next.Validate();
        org.Settings = next;
        audit.Record("organization.settings_changed", nameof(Organization), id, settings, id);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.Organization(id), ct);
        return ToDto(org);
    }

    public async Task<OrganizationDto> SetActiveAsync(Guid id, bool active, CancellationToken ct)
    {
        if (!currentUser.IsSuperAdmin()) throw new ForbiddenAccessException();
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(nameof(Organization), id);
        if (active) org.Activate(); else org.Deactivate();
        audit.Record(active ? "organization.activated" : "organization.deactivated", nameof(Organization), id, null, id);
        await db.SaveChangesAsync(ct);
        await cache.RemoveAsync(CacheKeys.Organization(id), ct);
        return ToDto(org);
    }

    public async Task<Guid> AssignAdministratorAsync(Guid id, AssignOrganizationAdminRequest request, CancellationToken ct)
    {
        if (!currentUser.IsSuperAdmin()) throw new ForbiddenAccessException("Only a Super Administrator can assign organization administrators.");
        if (!await db.Organizations.AnyAsync(o => o.Id == id, ct)) throw new NotFoundException(nameof(Organization), id);

        Guid userId;
        var existing = await identity.FindByEmailAsync(request.Email, ct);
        if (existing is not null)
        {
            if (existing.OrganizationId != id)
                throw new ConflictException("That email belongs to a user in another organization.");
            await identity.AddToRoleAsync(existing.Id, Roles.HrAdmin, ct);
            userId = existing.Id;
        }
        else
        {
            userId = await identity.CreateInvitedUserAsync(request.Email, request.FullName, id, null, [Roles.HrAdmin], ct);
        }

        audit.Record("organization.admin_assigned", nameof(Organization), id, new { userId }, id);
        await db.SaveChangesAsync(ct);
        return userId;
    }

    private void EnsureCanAccess(Guid id)
    {
        if (currentUser.IsSuperAdmin()) return;
        if (currentUser.OrganizationId != id) throw new NotFoundException(nameof(Organization), id);
    }

    private async Task<Organization> LoadForWriteAsync(Guid id, CancellationToken ct)
    {
        // HR admins may edit their own organization's profile and settings; Super Admins any organization.
        if (!currentUser.IsSuperAdmin() && !(currentUser.IsHrAdmin() && currentUser.OrganizationId == id))
            throw new ForbiddenAccessException();
        return await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException(nameof(Organization), id);
    }

    private static OrganizationSettings ToSettings(OrganizationSettingsDto s) => new()
    {
        TimeZoneId = s.TimeZoneId,
        WorkdayStart = s.WorkdayStart,
        WorkdayEnd = s.WorkdayEnd,
        LateGraceMinutes = s.LateGraceMinutes,
        EarlyDepartureGraceMinutes = s.EarlyDepartureGraceMinutes,
        CurrencyCode = s.CurrencyCode.ToUpperInvariant(),
        StandardWorkingDaysPerMonth = s.StandardWorkingDaysPerMonth,
        DeductUnpaidLeaveInPayroll = s.DeductUnpaidLeaveInPayroll,
        PolicyAcknowledgmentDays = s.PolicyAcknowledgmentDays
    };

    internal static OrganizationDto ToDto(Organization o) => new(
        o.Id, o.Name, o.Code, o.Industry, o.ContactEmail, o.Address, o.IsActive,
        new OrganizationSettingsDto(o.Settings.TimeZoneId, o.Settings.WorkdayStart, o.Settings.WorkdayEnd,
            o.Settings.LateGraceMinutes, o.Settings.EarlyDepartureGraceMinutes, o.Settings.CurrencyCode,
            o.Settings.StandardWorkingDaysPerMonth, o.Settings.DeductUnpaidLeaveInPayroll, o.Settings.PolicyAcknowledgmentDays),
        o.CreatedAtUtc);
}
