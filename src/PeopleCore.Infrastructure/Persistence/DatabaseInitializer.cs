using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PeopleCore.Infrastructure.Identity;
using PeopleCore.Infrastructure.Persistence.Seed;

namespace PeopleCore.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string Section = "Database";
    /// <summary>
    /// <c>Migrate</c> (default): apply EF Core migrations at startup.
    /// <c>None</c>: do nothing (apply migrations yourself with <c>dotnet ef database update</c>).
    /// <c>EnsureCreated</c>: integration tests only — creates the schema directly from the model.
    /// </summary>
    public string InitializationMode { get; set; } = "Migrate";
}

public sealed class SeedOptions
{
    public const string Section = "Seed";
    public bool Enabled { get; set; }
    /// <summary>Password for the development demo accounts. Override with Seed__DemoPassword.</summary>
    public string DemoPassword { get; set; } = DemoAccounts.DefaultPassword;
}

public static class DatabaseInitializer
{
    public static async Task InitializeDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var config = sp.GetRequiredService<IConfiguration>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("PeopleCore.DatabaseInitializer");
        var db = sp.GetRequiredService<AppDbContext>();
        var dbOptions = config.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var seed = config.GetSection(SeedOptions.Section).Get<SeedOptions>() ?? new SeedOptions();

        switch (dbOptions.InitializationMode.ToLowerInvariant())
        {
            case "migrate":
                if (!db.Database.GetMigrations().Any())
                {
                    logger.LogError("No EF Core migrations were found in PeopleCore.Infrastructure/Migrations. " +
                                    "Run scripts/add-initial-migration (.ps1 or .sh) once, then restart the API.");
                    return;
                }
                logger.LogInformation("Applying EF Core migrations...");
                await db.Database.MigrateAsync(ct);
                break;
            case "ensurecreated":
                await db.Database.EnsureCreatedAsync(ct);
                break;
            default:
                logger.LogInformation("Database initialization skipped (mode: {Mode})", dbOptions.InitializationMode);
                break;
        }

        var seeder = sp.GetRequiredService<DevelopmentDataSeeder>();
        await seeder.EnsureRolesAsync(ct);
        if (seed.Enabled) await seeder.SeedAsync(seed.DemoPassword, ct);
    }
}

/// <summary>Used by <c>dotnet ef</c> at design time (migrations), runs in the trusted system context.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__SqlServer")
                         ?? "Server=localhost,1433;Database=PeopleCore;User Id=sa;Password=Your_strong_password123;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connection, sql => sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;
        return new AppDbContext(options, new SystemCurrentUser(), TimeProvider.System);
    }
}
