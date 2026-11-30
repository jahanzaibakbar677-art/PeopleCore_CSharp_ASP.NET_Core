using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Asp.Versioning;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using PeopleCore.API.Filters;
using PeopleCore.API.Middleware;
using PeopleCore.Application.Common.Security;
using PeopleCore.Infrastructure.Identity;
using PeopleCore.Infrastructure.Persistence;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace PeopleCore.API.Extensions;

public static class ApiServiceExtensions
{
    public const string CorsPolicy = "default";
    public const string AuthRateLimitPolicy = "auth";

    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddControllers(o => o.Filters.Add<ValidationFilter>())
            .AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
                o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
            });
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
            ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        services.AddApiVersioning(o =>
            {
                o.DefaultApiVersion = new ApiVersion(1, 0);
                o.AssumeDefaultVersionWhenUnspecified = true;
                o.ReportApiVersions = true;
                o.ApiVersionReader = new UrlSegmentApiVersionReader();
            })
            .AddMvc()
            .AddApiExplorer(o =>
            {
                o.GroupNameFormat = "'v'VVV";
                o.SubstituteApiVersionInUrl = true;
            });

        services.AddJwtAuthentication(configuration);
        services.AddAuthorizationPolicies();
        services.AddRateLimiting(configuration);
        services.AddSwagger();

        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        services.AddCors(o => o.AddPolicy(CorsPolicy, p =>
        {
            if (origins.Length > 0) p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
            // No origins configured → no cross-origin access (secure default).
        }));
        return services;
    }

    private static void AddJwtAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var jwt = configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
        var key = jwt.GetSigningKey(); // fails fast at startup when the key is missing or too short

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false; // keep short claim names: sub, email, role, org_id ...
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = key,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = AppClaims.Subject,
                    RoleClaimType = AppClaims.Role
                };
                o.Events = new JwtBearerEvents
                {
                    // Reject tokens of deactivated users, or issued before a security-stamp change
                    // (password change/reset, role or permission change, deactivation).
                    OnTokenValidated = async ctx =>
                    {
                        var sub = ctx.Principal?.FindFirst(AppClaims.Subject)?.Value;
                        var stamp = ctx.Principal?.FindFirst(AppClaims.SecurityStamp)?.Value;
                        if (!Guid.TryParse(sub, out var userId)) { ctx.Fail("Invalid subject."); return; }
                        var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                        var current = await db.Users.AsNoTracking().Where(u => u.Id == userId && u.IsActive)
                            .Select(u => u.SecurityStamp).FirstOrDefaultAsync(ctx.HttpContext.RequestAborted);
                        if (current is null || current != stamp) ctx.Fail("Token is no longer valid.");
                    }
                };
            });
    }

    private static void AddAuthorizationPolicies(this IServiceCollection services)
    {
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Authenticated, p => p.RequireAuthenticatedUser())
            .AddPolicy(Policies.SuperAdminOnly, p => p.RequireRole(Roles.SuperAdmin))
            .AddPolicy(Policies.HrOrAbove, p => p.RequireRole(Roles.SuperAdmin, Roles.HrAdmin))
            .AddPolicy(Policies.ManagerOrAbove, p => p.RequireRole(Roles.SuperAdmin, Roles.HrAdmin, Roles.Manager))
            .AddPolicy(Policies.CanManagePayroll, p => p.RequireRole(Roles.SuperAdmin, Roles.HrAdmin))
            .AddPolicy(Policies.CanViewSalary, p => p.RequireAssertion(ctx =>
                ctx.User.IsInRole(Roles.SuperAdmin) || ctx.User.IsInRole(Roles.HrAdmin)
                || ctx.User.HasClaim(Permissions.ClaimType, Permissions.SalaryView)));
    }

    private static void AddRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var authLimit = configuration.GetValue("RateLimiting:AuthPermitLimit", 10);
        var globalLimit = configuration.GetValue("RateLimiting:GlobalPermitLimit", 300);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Brute-force protection for login / refresh / password reset (per client IP).
            o.AddPolicy(AuthRateLimitPolicy, ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = authLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            // General per-user (or per-IP when anonymous) limit.
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetSlidingWindowLimiter(
                ctx.User.FindFirst(AppClaims.Subject)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = globalLimit, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0
                }));
        });
    }

    private static void AddSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "PeopleCore API",
                Version = "v1",
                Description = "Enterprise HR & Employee Management System — ASP.NET Core Web API (portfolio project). " +
                              "Authenticate with POST /api/v1/auth/login, then click Authorize and paste the access token. " +
                              "Super Administrators can scope a request to one organization with the X-Organization-Id header."
            });
            var scheme = new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "JWT access token",
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            };
            c.AddSecurityDefinition("Bearer", scheme);
            c.AddSecurityRequirement(new OpenApiSecurityRequirement { [scheme] = Array.Empty<string>() });
            c.OperationFilter<OrganizationHeaderOperationFilter>();
            c.CustomSchemaIds(t => t.FullName?.Replace("+", ".") ?? t.Name);
        });
    }
}

/// <summary>Documents the optional X-Organization-Id header (used by Super Administrators).</summary>
public sealed class OrganizationHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        operation.Parameters ??= new List<OpenApiParameter>();
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = CurrentUser.OrganizationHeader,
            In = ParameterLocation.Header,
            Required = false,
            Description = "Super Administrator only: scope this request to one organization.",
            Schema = new OpenApiSchema { Type = "string", Format = "uuid" }
        });
    }
}
