using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using PeopleCore.Infrastructure.Persistence.Seed;
using PeopleCore.IntegrationTests.Infrastructure;

namespace PeopleCore.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AuthTests(PeopleCoreApiFactory factory)
{
    [Fact]
    public async Task Valid_login_returns_tokens_roles_and_organization()
    {
        var client = factory.CreateClient();
        var auth = await PeopleCoreApiFactory.LoginAsync(client, DemoAccounts.NorthwindEmployee);

        Assert.False(string.IsNullOrEmpty(auth.GetProperty("accessToken").GetString()));
        Assert.False(string.IsNullOrEmpty(auth.GetProperty("refreshToken").GetString()));
        var user = auth.GetProperty("user");
        Assert.Equal("Northwind Dynamics", user.GetProperty("organizationName").GetString());
        Assert.Contains(user.GetProperty("roles").EnumerateArray(), r => r.GetString() == "Employee");
    }

    [Fact]
    public async Task Invalid_password_returns_401_problem_details()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/v1/auth/login",
            new { email = DemoAccounts.ContosoEmployee, password = "Wrong#Password1" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal("unauthorized", problem.GetProperty("code").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Missing_or_forged_token_is_rejected()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/employees")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJlLW5vdC12YWxpZA");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/employees")).StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_tokens_and_reuse_revokes_the_whole_family()
    {
        var client = factory.CreateClient();
        var first = await PeopleCoreApiFactory.LoginAsync(client, DemoAccounts.NorthwindEmployee2);
        var original = first.GetProperty("refreshToken").GetString();

        var rotated = await client.PostJsonAsync("/api/v1/auth/refresh", new { refreshToken = original }).ExpectAsync(HttpStatusCode.OK);
        var next = rotated.GetProperty("refreshToken").GetString();
        Assert.NotEqual(original, next);

        // Replaying the old token is detected as theft …
        await client.PostJsonAsync("/api/v1/auth/refresh", new { refreshToken = original }).ExpectAsync(HttpStatusCode.Unauthorized);
        // … and the legitimate successor is revoked as well.
        await client.PostJsonAsync("/api/v1/auth/refresh", new { refreshToken = next }).ExpectAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_revokes_the_refresh_token()
    {
        var client = factory.CreateClient();
        var auth = await PeopleCoreApiFactory.LoginAsync(client, DemoAccounts.NorthwindManager);
        var refresh = auth.GetProperty("refreshToken").GetString();
        await client.PostJsonAsync("/api/v1/auth/logout", new { refreshToken = refresh }).ExpectAsync(HttpStatusCode.NoContent);
        await client.PostJsonAsync("/api/v1/auth/refresh", new { refreshToken = refresh }).ExpectAsync(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Me_endpoint_returns_the_authenticated_user()
    {
        var client = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var me = await client.GetJsonAsync("/api/v1/auth/me");
        Assert.Equal(DemoAccounts.NorthwindHr, me.GetProperty("email").GetString());
        Assert.Contains(me.GetProperty("roles").EnumerateArray(), r => r.GetString() == "HRAdmin");
    }

    [Fact]
    public async Task Role_restrictions_are_enforced()
    {
        var employee = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/v1/reports/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/v1/audit-logs")).StatusCode);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/v1/reports/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/v1/reports/payroll")).StatusCode);

        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await hr.GetAsync("/api/v1/system/settings")).StatusCode);
    }

    [Fact]
    public async Task Invalid_request_body_returns_400_with_field_errors()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var problem = await hr.PostJsonAsync("/api/v1/departments", new { name = "", code = "lower case" }).ExpectAsync(HttpStatusCode.BadRequest);
        var errors = problem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("name", out _));
        Assert.True(errors.TryGetProperty("code", out _));
    }
}

[Collection(ApiCollection.Name)]
public class PlatformTests(PeopleCoreApiFactory factory)
{
    [Fact]
    public async Task Health_endpoints_report_healthy()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Contains("sqlserver", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OpenApi_document_is_served_with_versioned_routes()
    {
        var response = await factory.CreateClient().GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/v1/employees", body);
        Assert.Contains("/api/v1/leave/requests/{id}/approve", body);
        Assert.Contains("bearer", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Security_headers_are_present()
    {
        var response = await factory.CreateClient().GetAsync("/health/live");
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }
}
