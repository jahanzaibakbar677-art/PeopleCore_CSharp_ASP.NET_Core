using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Infrastructure.Identity;
using PeopleCore.Infrastructure.Services;
using PeopleCore.UnitTests.Application;

namespace PeopleCore.UnitTests.Infrastructure;

/// <summary>Data-access level tenant isolation (query filters + write guard in AppDbContext).</summary>
public class TenantIsolationTests : ServiceTestBase
{
    [Fact]
    public async Task Query_filter_hides_other_organizations_rows()
    {
        Seed(NewEmployee(OrgA, "A-1"), NewEmployee(OrgB, "B-1"));
        AsHr(OrgA);
        var numbers = await Db.Employees.Select(e => e.EmployeeNumber).ToListAsync();
        Assert.Equal(new[] { "A-1" }, numbers);
    }

    [Fact]
    public async Task Super_admin_without_selected_organization_sees_all_tenants()
    {
        Seed(NewEmployee(OrgA, "A-1"), NewEmployee(OrgB, "B-1"));
        User.ActAs(OrgA, null, Roles.SuperAdmin);
        User.OrganizationId = null;
        Assert.Equal(2, await Db.Employees.CountAsync());
    }

    [Fact]
    public async Task Inserting_a_row_for_another_organization_is_blocked()
    {
        AsHr(OrgA);
        Db.Departments.Add(new Department { OrganizationId = OrgB, Name = "Sneaky", Code = "SNK" });
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Db.SaveChangesAsync());
    }

    [Fact]
    public async Task New_rows_are_stamped_with_the_callers_organization()
    {
        AsHr(OrgA);
        var dept = new Department { Name = "Stamped", Code = "STP" };
        Db.Departments.Add(dept);
        await Db.SaveChangesAsync();
        Assert.Equal(OrgA, dept.OrganizationId);
        Assert.NotEqual(default, dept.CreatedAtUtc);
    }

    [Fact]
    public async Task Moving_a_row_between_organizations_is_blocked()
    {
        var dept = new Department { OrganizationId = OrgA, Name = "Move", Code = "MOV" };
        Seed(dept);
        User.ActAs(OrgA, null, Roles.SuperAdmin);
        User.OrganizationId = null; // even a super admin cannot re-parent tenant data
        var tracked = await Db.Departments.SingleAsync(d => d.Id == dept.Id);
        tracked.OrganizationId = OrgB;
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => Db.SaveChangesAsync());
    }

    [Fact]
    public async Task Unauthenticated_context_sees_no_tenant_rows()
    {
        Seed(NewEmployee(OrgA, "A-1"));
        User.ActAs(OrgA, null);
        User.OrganizationId = null;
        Assert.Equal(0, await Db.Employees.CountAsync());
    }
}

public class SecurityInfrastructureTests
{
    private static JwtTokenService CreateTokenService(out JwtOptions options)
    {
        options = new JwtOptions { Issuer = "test", Audience = "test-clients", SigningKey = "unit-test-signing-key-0123456789-abcdef", AccessTokenMinutes = 15 };
        return new JwtTokenService(Options.Create(options), TimeProvider.System);
    }

    [Fact]
    public async Task Access_token_is_signed_and_carries_tenant_role_and_permission_claims()
    {
        var service = CreateTokenService(out var options);
        var user = new ApplicationUser { Id = Guid.NewGuid(), Email = "a@b.dev", FullName = "A B", OrganizationId = Guid.NewGuid(), EmployeeId = Guid.NewGuid(), SecurityStamp = "stamp" };

        var (token, expires) = service.CreateAccessToken(user, [Roles.Manager], [Permissions.SalaryView]);

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = options.Issuer, ValidAudience = options.Audience, IssuerSigningKey = options.GetSigningKey()
        });
        Assert.True(result.IsValid);
        Assert.Equal(user.OrganizationId.ToString(), result.Claims[AppClaims.OrganizationId]);
        Assert.Equal(user.EmployeeId.ToString(), result.Claims[AppClaims.EmployeeId]);
        Assert.Equal(Roles.Manager, result.Claims[AppClaims.Role]?.ToString());
        Assert.True(expires > DateTime.UtcNow.AddMinutes(14));
    }

    [Fact]
    public async Task Token_signed_with_another_key_is_rejected()
    {
        var service = CreateTokenService(out var options);
        var (token, _) = service.CreateAccessToken(new ApplicationUser { Id = Guid.NewGuid(), FullName = "X" }, [], []);
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = options.Issuer, ValidAudience = options.Audience,
            IssuerSigningKey = new JwtOptions { SigningKey = "a-completely-different-signing-key-987654321" }.GetSigningKey()
        });
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Refresh_tokens_are_random_and_hashed_deterministically()
    {
        var service = CreateTokenService(out _);
        var a = service.GenerateRefreshToken();
        var b = service.GenerateRefreshToken();
        Assert.NotEqual(a, b);
        Assert.Equal(service.HashToken(a), service.HashToken(a));
        Assert.NotEqual(a, service.HashToken(a)); // the raw token is never what gets stored
        Assert.Equal(64, service.HashToken(a).Length);
    }

    [Fact]
    public void Short_signing_key_fails_fast()
    {
        Assert.Throws<InvalidOperationException>(() => new JwtOptions { SigningKey = "too-short" }.GetSigningKey());
    }

    [Fact]
    public void Audit_metadata_never_contains_secrets_or_salary_figures()
    {
        var json = AuditService.Serialize(new { employeeId = Guid.Empty, password = "p@ss", refreshToken = "abc", netSalary = 1000m, reason = "ok" });
        using var doc = JsonDocument.Parse(json!);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("employeeId", names);
        Assert.Contains("reason", names);
        Assert.DoesNotContain("password", names);
        Assert.DoesNotContain("refreshToken", names);
        Assert.DoesNotContain("netSalary", names);
    }

    [Fact]
    public void Refresh_token_entity_tracks_rotation()
    {
        var now = DateTime.UtcNow;
        var token = new RefreshToken { ExpiresAtUtc = now.AddDays(1) };
        Assert.True(token.IsActive(now));
        token.Revoke(now, "rotated", "next-hash");
        Assert.False(token.IsActive(now));
        Assert.Equal("next-hash", token.ReplacedByTokenHash);
    }
}
