using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PeopleCore.Application.Common;
using PeopleCore.Application.Common.Interfaces;
using PeopleCore.Application.Features.Administration;
using PeopleCore.Application.Features.Attendance;
using PeopleCore.Application.Features.Departments;
using PeopleCore.Application.Features.Employees;
using PeopleCore.Application.Features.JobPositions;
using PeopleCore.Application.Features.Leave;
using PeopleCore.Application.Features.Lifecycle;
using PeopleCore.Application.Features.Notifications;
using PeopleCore.Application.Features.Organizations;
using PeopleCore.Application.Features.Payroll;
using PeopleCore.Application.Features.Performance;
using PeopleCore.Application.Features.Policies;
using PeopleCore.Application.Features.Reports;
using PeopleCore.Application.Features.Users;

namespace PeopleCore.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, ServiceLifetime.Scoped, includeInternalTypes: true);
        services.AddSingleton(TimeProvider.System);

        services.AddScoped<IAccessScope, AccessScope>();
        services.AddScoped<INotificationService, NotificationWriter>();

        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IOrganizationService, OrganizationService>();
        services.AddScoped<IDepartmentService, DepartmentService>();
        services.AddScoped<IJobPositionService, JobPositionService>();
        services.AddScoped<IEmployeeService, EmployeeService>();
        services.AddScoped<IOnboardingService, OnboardingService>();
        services.AddScoped<IOffboardingService, OffboardingService>();
        services.AddScoped<IAttendanceService, AttendanceService>();
        services.AddScoped<ILeaveService, LeaveService>();
        services.AddScoped<IPayrollService, PayrollService>();
        services.AddScoped<IPerformanceService, PerformanceService>();
        services.AddScoped<IPolicyService, PolicyService>();
        services.AddScoped<INotificationQueryService, NotificationQueryService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
        services.AddScoped<ISystemSettingsService, SystemSettingsService>();
        return services;
    }
}
