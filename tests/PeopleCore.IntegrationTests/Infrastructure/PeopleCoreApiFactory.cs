using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using PeopleCore.Infrastructure.Persistence.Seed;
using Testcontainers.MsSql;

namespace PeopleCore.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real API against a disposable SQL Server container (Testcontainers). The schema is created from the
/// EF Core model and the development seed runs, so tests use the same demo tenants/accounts documented in the README.
/// Requires Docker. Redis is replaced by the in-memory distributed cache (no Redis connection string).
/// </summary>
public sealed class PeopleCoreApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .WithPassword("Integration_Test_Pa55!")
        .Build();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public async Task InitializeAsync()
    {
        await _sql.StartAsync();
        _ = Server; // force host start → schema creation + seeding
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _sql.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        // UseSetting values are visible to Program.cs while services are registered (unlike late configuration sources).
        builder.UseSetting("ConnectionStrings:SqlServer", _sql.GetConnectionString());
        builder.UseSetting("ConnectionStrings:Redis", "");
        builder.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789-abcdefgh");
        builder.UseSetting("Database:InitializationMode", "EnsureCreated");
        builder.UseSetting("Seed:Enabled", "true");
        builder.UseSetting("BackgroundJobs:Enabled", "false");
        builder.UseSetting("RateLimiting:AuthPermitLimit", "100000");
        builder.UseSetting("RateLimiting:GlobalPermitLimit", "100000");
        builder.UseSetting("Swagger:Enabled", "true");
    }

    public async Task<HttpClient> ClientForAsync(string email, string? organizationHeader = null)
    {
        var client = CreateClient();
        var token = await LoginAsync(client, email);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("accessToken").GetString());
        if (organizationHeader is not null) client.DefaultRequestHeaders.Add("X-Organization-Id", organizationHeader);
        return client;
    }

    public static async Task<JsonElement> LoginAsync(HttpClient client, string email, string password = DemoAccounts.DefaultPassword)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Json);
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<PeopleCoreApiFactory>
{
    public const string Name = "api";
}

public static class HttpExtensions
{
    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(PeopleCoreApiFactory.Json);

    public static async Task<JsonElement> GetJsonAsync(this HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        if (!response.IsSuccessStatusCode)
            Assert.Fail($"GET {url} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.ReadJsonAsync();
    }

    public static Task<HttpResponseMessage> PostJsonAsync(this HttpClient client, string url, object? body = null) =>
        client.PostAsJsonAsync(url, body ?? new { }, PeopleCoreApiFactory.Json);

    public static Task<HttpResponseMessage> PutJsonAsync(this HttpClient client, string url, object body) =>
        client.PutAsJsonAsync(url, body, PeopleCoreApiFactory.Json);

    public static async Task<JsonElement> ExpectAsync(this Task<HttpResponseMessage> call, HttpStatusCode expected)
    {
        var response = await call;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected} but got {(int)response.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    public static Guid Id(this JsonElement e, string property = "id") => e.GetProperty(property).GetGuid();

    public static IEnumerable<JsonElement> Items(this JsonElement page) => page.GetProperty("items").EnumerateArray();
}
