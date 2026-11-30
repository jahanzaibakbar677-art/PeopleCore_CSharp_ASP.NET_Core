using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Infrastructure.BackgroundJobs;
using PeopleCore.Infrastructure.Caching;
using PeopleCore.Infrastructure.Identity;
using PeopleCore.Infrastructure.Persistence;
using PeopleCore.Infrastructure.Persistence.Seed;
using PeopleCore.Infrastructure.Services;

namespace PeopleCore.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var sqlConnection = configuration.GetConnectionString("SqlServer");
        if (string.IsNullOrWhiteSpace(sqlConnection))
            throw new InvalidOperationException("ConnectionStrings:SqlServer is not configured (set ConnectionStrings__SqlServer).");

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();

        // Note: no EnableRetryOnFailure — the leave/payroll workflows use explicit (serializable) transactions,
        // which SQL Server's retrying execution strategy does not allow without wrapping every unit of work.
        services.AddDbContext<AppDbContext>(options => options.UseSqlServer(sqlConnection,
            sql => sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)));
        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddDataProtection();
        services.AddIdentityCore<ApplicationUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireUppercase = true;
                o.Password.RequireNonAlphanumeric = true;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(24));

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.Section));
        services.Configure<AppUrlOptions>(configuration.GetSection(AppUrlOptions.Section));
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.Section));
        services.Configure<BackgroundJobOptions>(configuration.GetSection(BackgroundJobOptions.Section));

        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IIdentityService, IdentityService>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddSingleton<IEmailSender, DevelopmentEmailSender>();
        services.AddScoped<DevelopmentDataSeeder>();

        // Redis distributed cache when configured; in-memory fallback otherwise (local runs / tests).
        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddStackExchangeRedisCache(o =>
            {
                o.Configuration = redis;
                o.InstanceName = "peoplecore:";
            });
            services.AddSingleton(new RedisConnectionInfo(redis));
            services.AddSingleton<RedisHealthCheck>();
        }
        else
        {
            services.AddDistributedMemoryCache();
        }
        services.AddSingleton<ICacheService, DistributedCacheService>();

        var health = services.AddHealthChecks()
            .AddDbContextCheck<AppDbContext>("sqlserver", HealthStatus.Unhealthy, ["ready"]);
        if (!string.IsNullOrWhiteSpace(redis))
            health.AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded, ["ready"]);

        services.AddHostedService<RefreshTokenCleanupJob>();
        services.AddHostedService<NotificationDispatchJob>();
        services.AddHostedService<HrReminderJob>();
        return services;
    }
}
