using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Infrastructure.Persistence;

namespace PeopleCore.UnitTests.Application;

/// <summary>Mutable caller used to switch identities between steps of a test.</summary>
public sealed class TestCurrentUser : ICurrentUser
{
    public Guid? UserId { get; set; } = Guid.NewGuid();
    public string? Email { get; set; } = "tester@test.dev";
    public Guid? OrganizationId { get; set; }
    public Guid? EmployeeId { get; set; }
    public IReadOnlyCollection<string> Roles { get; set; } = [];
    public bool IsAuthenticated => UserId.HasValue;
    public bool IsSystem { get; set; }
    public string? IpAddress => "127.0.0.1";
    public HashSet<string> Permissions { get; } = [];
    public bool HasPermission(string permission) => Permissions.Contains(permission);

    public void ActAs(Guid orgId, Employee? employee, params string[] roles)
    {
        IsSystem = false;
        UserId = employee?.UserId ?? Guid.NewGuid();
        OrganizationId = orgId;
        EmployeeId = employee?.Id;
        Roles = roles;
        Permissions.Clear();
    }

    public void ActAsSystem()
    {
        IsSystem = true;
        Roles = [];
        OrganizationId = null;
    }
}

/// <summary>Cache that never stores anything, so tests always exercise the database queries.</summary>
public sealed class PassThroughCache : ICacheService
{
    public Task<T?> GetAsync<T>(string key, CancellationToken ct = default) => Task.FromResult<T?>(default);
    public Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveAsync(string key, CancellationToken ct = default) => Task.CompletedTask;
    public Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan ttl, CancellationToken ct = default) => factory(ct);
}

/// <summary>
/// Each test gets an isolated EF Core InMemory database using the real <see cref="AppDbContext"/>, so tenant query
/// filters and the tenant write-guard are exercised exactly as in production. External collaborators are Moq mocks.
/// </summary>
public abstract class ServiceTestBase : IDisposable
{
    protected readonly TestCurrentUser User = new();
    protected readonly FixedTimeProvider Clock = new(TestData.Now);
    protected readonly Mock<IAuditService> Audit = new();
    protected readonly Mock<INotificationService> Notifications = new();
    protected readonly Mock<IIdentityService> Identity = new();
    protected readonly ICacheService Cache = new PassThroughCache();
    protected readonly AppDbContext Db;

    protected readonly Guid OrgA = Guid.NewGuid();
    protected readonly Guid OrgB = Guid.NewGuid();

    protected ServiceTestBase()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"peoplecore-{Guid.NewGuid()}")
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        Db = new AppDbContext(options, User, Clock);

        User.ActAsSystem();
        Db.Organizations.AddRange(
            new Organization { Id = OrgA, Name = "Org A", Code = "ORGA", Settings = TestData.Settings() },
            new Organization { Id = OrgB, Name = "Org B", Code = "ORGB", Settings = TestData.Settings() });
        Db.SaveChanges();
    }

    protected AccessScope Scope => new(Db, User);

    /// <summary>Adds entities as the trusted system context, then clears the tracker so tests read fresh state.</summary>
    protected void Seed(params object[] entities)
    {
        var previous = (User.IsSystem, User.OrganizationId, User.Roles, User.EmployeeId, User.UserId);
        User.ActAsSystem();
        Db.AddRange(entities);
        Db.SaveChanges();
        Db.ChangeTracker.Clear();
        (User.IsSystem, User.OrganizationId, User.Roles, User.EmployeeId, User.UserId) = previous;
    }

    protected Employee NewEmployee(Guid org, string number, Guid? managerId = null, Guid? departmentId = null, bool withUser = true)
    {
        var e = TestData.Employee(org, number, managerId: managerId, departmentId: departmentId);
        if (withUser) e.UserId = Guid.NewGuid();
        return e;
    }

    protected void AsHr(Guid org) => User.ActAs(org, null, Roles.HrAdmin);
    protected void AsManager(Guid org, Employee manager) => User.ActAs(org, manager, Roles.Manager, Roles.Employee);
    protected void AsEmployee(Guid org, Employee employee) => User.ActAs(org, employee, Roles.Employee);

    public void Dispose()
    {
        Db.Dispose();
        GC.SuppressFinalize(this);
    }
}
