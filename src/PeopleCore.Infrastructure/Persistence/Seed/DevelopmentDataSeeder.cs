using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PeopleCore.Application.Common.Security;
using PeopleCore.Domain.Entities;
using PeopleCore.Domain.Enums;
using PeopleCore.Domain.Services;
using PeopleCore.Domain.ValueObjects;
using PeopleCore.Infrastructure.Identity;

namespace PeopleCore.Infrastructure.Persistence.Seed;

/// <summary>Well-known demo identities (development only — fake data).</summary>
public static class DemoAccounts
{
    public const string DefaultPassword = "PeopleCore#2026";
    public const string SuperAdmin = "superadmin@peoplecore.dev";
    public const string NorthwindHr = "hr.admin@northwind.dev";
    public const string NorthwindManager = "eng.manager@northwind.dev";
    public const string NorthwindEmployee = "employee@northwind.dev";
    public const string NorthwindEmployee2 = "liam.walker@northwind.dev";
    public const string ContosoHr = "hr.admin@contoso.dev";
    public const string ContosoEmployee = "employee@contoso.dev";
    public const string NorthwindCode = "NWD";
    public const string ContosoCode = "CTH";
}

/// <summary>
/// Idempotent development seed: two organizations (to demonstrate tenant isolation), departments, positions,
/// 18 employees, demo accounts for every role, attendance, leave, payroll, policies, reviews and onboarding.
/// </summary>
public sealed class DevelopmentDataSeeder(
    AppDbContext db,
    UserManager<ApplicationUser> users,
    RoleManager<ApplicationRole> roles,
    TimeProvider clock,
    ILogger<DevelopmentDataSeeder> logger)
{
    private readonly Random _random = new(20260101); // deterministic demo data
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private DateOnly Today => DateOnly.FromDateTime(Now);

    public async Task EnsureRolesAsync(CancellationToken ct = default)
    {
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new ApplicationRole(role) { Id = Guid.NewGuid(), Description = $"{role} role" });
        }
    }

    public async Task SeedAsync(string demoPassword, CancellationToken ct = default)
    {
        await EnsureRolesAsync(ct);
        if (await db.Organizations.IgnoreQueryFilters().AnyAsync(ct))
        {
            logger.LogInformation("Seed skipped: organizations already exist");
            return;
        }

        await CreateUserAsync(DemoAccounts.SuperAdmin, "Sam Admin", null, null, [Roles.SuperAdmin], demoPassword);

        var northwind = await SeedNorthwindAsync(demoPassword, ct);
        var contoso = await SeedContosoAsync(demoPassword, ct);

        db.SystemSettings.AddRange(
            new SystemSetting { Key = "platform:name", Value = "PeopleCore", Description = "Display name of the platform." },
            new SystemSetting { Key = "platform:support-email", Value = "support@peoplecore.dev", Description = "Support contact (demo)." });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Development data seeded: organizations {Northwind} and {Contoso}", northwind.Name, contoso.Name);
    }

    // ------------------------------------------------------------------ Northwind Dynamics (main demo tenant)

    private async Task<Organization> SeedNorthwindAsync(string password, CancellationToken ct)
    {
        var org = new Organization
        {
            Name = "Northwind Dynamics", Code = DemoAccounts.NorthwindCode, Industry = "Software", ContactEmail = "people@northwind.dev",
            Address = "100 Demo Street, Springfield",
            Settings = new OrganizationSettings { TimeZoneId = "UTC", CurrencyCode = "USD", WorkdayStart = new(9, 0), WorkdayEnd = new(17, 0) }
        };
        db.Organizations.Add(org);

        var eng = Dept(org, "Engineering", "ENG");
        var hr = Dept(org, "Human Resources", "HR");
        var fin = Dept(org, "Finance", "FIN");
        var sales = Dept(org, "Sales", "SAL");

        var swe = Position(org, eng, "Software Engineer", "SWE", "L2", 4500, 7000);
        var sswe = Position(org, eng, "Senior Software Engineer", "SSWE", "L3", 6500, 9500);
        var engMgr = Position(org, eng, "Engineering Manager", "ENG-MGR", "M1", 8500, 12000);
        var hrSpec = Position(org, hr, "HR Specialist", "HR-SPEC", "L2", 3500, 5500);
        var hrMgr = Position(org, hr, "HR Manager", "HR-MGR", "M1", 7000, 10000);
        var analyst = Position(org, fin, "Financial Analyst", "FIN-ANL", "L2", 4500, 6500);
        var rep = Position(org, sales, "Sales Representative", "SALES-REP", "L1", 3000, 5000);

        var l1 = Structure(org, "Associate", "L1", 3500m);
        var l2 = Structure(org, "Professional", "L2", 5500m);
        var l3 = Structure(org, "Senior Professional", "L3", 7500m);
        var m1 = Structure(org, "Manager", "M1", 9500m);

        var hannah = Emp(org, "NWD-0001", "Hannah", "Reyes", DemoAccounts.NorthwindHr, hr, hrMgr, null, m1, Today.AddYears(-5));
        var marcus = Emp(org, "NWD-0002", "Marcus", "Chen", DemoAccounts.NorthwindManager, eng, engMgr, null, m1, Today.AddYears(-4));
        var emily = Emp(org, "NWD-0003", "Emily", "Carter", DemoAccounts.NorthwindEmployee, eng, swe, marcus, l2, Today.AddYears(-2));
        var liam = Emp(org, "NWD-0004", "Liam", "Walker", DemoAccounts.NorthwindEmployee2, eng, sswe, marcus, l3, Today.AddYears(-3));
        var sofia = Emp(org, "NWD-0005", "Sofia", "Martinez", "sofia.martinez@northwind.dev", eng, swe, marcus, l2, Today.AddMonths(-18));
        var noah = Emp(org, "NWD-0006", "Noah", "Patel", "noah.patel@northwind.dev", eng, swe, marcus, l2, Today.AddMonths(-10));
        var ava = Emp(org, "NWD-0007", "Ava", "Thompson", "ava.thompson@northwind.dev", hr, hrSpec, hannah, l1, Today.AddYears(-1));
        var oliver = Emp(org, "NWD-0008", "Oliver", "Nguyen", "oliver.nguyen@northwind.dev", fin, analyst, hannah, l2, Today.AddYears(-3));
        var mia = Emp(org, "NWD-0009", "Mia", "Johnson", "mia.johnson@northwind.dev", fin, analyst, oliver, l2, Today.AddMonths(-8));
        var ethan = Emp(org, "NWD-0010", "Ethan", "Brown", "ethan.brown@northwind.dev", sales, rep, hannah, l1, Today.AddMonths(-14));
        var isabella = Emp(org, "NWD-0011", "Isabella", "Garcia", "isabella.garcia@northwind.dev", sales, rep, ethan, l1, Today.AddMonths(-6));
        var newHire = Emp(org, "NWD-0012", "Lucas", "Kim", "lucas.kim@northwind.dev", eng, swe, marcus, l2, Today.AddDays(-3), EmploymentStatus.Onboarding);
        var former = Emp(org, "NWD-0013", "Grace", "Lee", "grace.lee@northwind.dev", sales, rep, ethan, l1, Today.AddYears(-2), EmploymentStatus.Resigned);
        former.ExitDate = Today.AddMonths(-1);
        former.History.Add(EmploymentHistory.For(former, EmploymentChangeType.Exit, former.ExitDate.Value, "Active", "Resigned", "Relocation", null));

        eng.ManagerEmployeeId = marcus.Id;
        hr.ManagerEmployeeId = hannah.Id;
        fin.ManagerEmployeeId = oliver.Id;
        sales.ManagerEmployeeId = ethan.Id;
        await db.SaveChangesAsync(ct);

        // Demo accounts (each linked to an employee profile).
        hannah.UserId = await CreateUserAsync(DemoAccounts.NorthwindHr, hannah.FullName, org.Id, hannah.Id, [Roles.HrAdmin, Roles.Employee], password);
        marcus.UserId = await CreateUserAsync(DemoAccounts.NorthwindManager, marcus.FullName, org.Id, marcus.Id, [Roles.Manager, Roles.Employee], password);
        emily.UserId = await CreateUserAsync(DemoAccounts.NorthwindEmployee, emily.FullName, org.Id, emily.Id, [Roles.Employee], password);
        liam.UserId = await CreateUserAsync(DemoAccounts.NorthwindEmployee2, liam.FullName, org.Id, liam.Id, [Roles.Employee], password);

        var current = new[] { hannah, marcus, emily, liam, sofia, noah, ava, oliver, mia, ethan, isabella };
        var leaveTypes = SeedLeaveTypes(org);
        SeedBalancesAndRequests(org, current, leaveTypes, marcus, hannah);
        SeedAttendance(org, current);
        SeedOnboarding(org, newHire);
        SeedPayroll(org, current, PayrollStatus.PAID);
        SeedPolicies(org, current);
        SeedReviews(org, marcus, [emily, liam, sofia, noah]);
        await db.SaveChangesAsync(ct);
        return org;
    }

    // ------------------------------------------------------------------ Contoso Health (second tenant — isolation demo)

    private async Task<Organization> SeedContosoAsync(string password, CancellationToken ct)
    {
        var org = new Organization
        {
            Name = "Contoso Health", Code = DemoAccounts.ContosoCode, Industry = "Healthcare", ContactEmail = "hr@contoso.dev",
            Settings = new OrganizationSettings { TimeZoneId = "America/New_York", CurrencyCode = "USD", WorkdayStart = new(8, 0), WorkdayEnd = new(16, 30) }
        };
        db.Organizations.Add(org);
        var ops = Dept(org, "Operations", "OPS");
        var clinical = Dept(org, "Clinical Services", "CLN");
        var coord = Position(org, ops, "Operations Coordinator", "OPS-COORD", "L1", 3200, 4800);
        var opsMgr = Position(org, ops, "Operations Manager", "OPS-MGR", "M1", 7000, 9500);
        var nurse = Position(org, clinical, "Nurse Practitioner", "NP", "L3", 6000, 8500);
        var s1 = Structure(org, "Staff", "S1", 4000m);
        var s2 = Structure(org, "Clinical", "S2", 6800m);

        var olivia = Emp(org, "CTH-0001", "Olivia", "Bennett", DemoAccounts.ContosoHr, ops, opsMgr, null, s2, Today.AddYears(-6));
        var james = Emp(org, "CTH-0002", "James", "Okafor", DemoAccounts.ContosoEmployee, ops, coord, olivia, s1, Today.AddYears(-1));
        var chloe = Emp(org, "CTH-0003", "Chloe", "Dubois", "chloe.dubois@contoso.dev", clinical, nurse, olivia, s2, Today.AddYears(-2));
        var daniel = Emp(org, "CTH-0004", "Daniel", "Schmidt", "daniel.schmidt@contoso.dev", clinical, nurse, chloe, s2, Today.AddMonths(-9));
        var zoe = Emp(org, "CTH-0005", "Zoe", "Ivanova", "zoe.ivanova@contoso.dev", ops, coord, olivia, s1, Today.AddMonths(-4));
        ops.ManagerEmployeeId = olivia.Id;
        clinical.ManagerEmployeeId = chloe.Id;
        await db.SaveChangesAsync(ct);

        olivia.UserId = await CreateUserAsync(DemoAccounts.ContosoHr, olivia.FullName, org.Id, olivia.Id, [Roles.HrAdmin, Roles.Employee], password);
        james.UserId = await CreateUserAsync(DemoAccounts.ContosoEmployee, james.FullName, org.Id, james.Id, [Roles.Employee], password);

        var current = new[] { olivia, james, chloe, daniel, zoe };
        var leaveTypes = SeedLeaveTypes(org);
        SeedBalancesAndRequests(org, current, leaveTypes, olivia, olivia);
        SeedAttendance(org, current);
        SeedPayroll(org, current, PayrollStatus.CALCULATED);
        SeedPolicies(org, current);
        await db.SaveChangesAsync(ct);
        return org;
    }

    // ------------------------------------------------------------------ building blocks

    private Department Dept(Organization org, string name, string code)
    {
        var d = new Department { OrganizationId = org.Id, Name = name, Code = code, Description = $"{name} department" };
        db.Departments.Add(d);
        return d;
    }

    private JobPosition Position(Organization org, Department dept, string title, string code, string level, decimal min, decimal max)
    {
        var p = new JobPosition { OrganizationId = org.Id, DepartmentId = dept.Id, Title = title, Code = code, Level = level, Description = $"{title} role" };
        p.SetSalaryRange(min, max);
        db.JobPositions.Add(p);
        return p;
    }

    private SalaryStructure Structure(Organization org, string name, string code, decimal basic)
    {
        var s = new SalaryStructure { OrganizationId = org.Id, Name = name, Code = code, BasicSalary = basic, CurrencyCode = org.Settings.CurrencyCode };
        void Add(string n, SalaryComponentType t, CalculationMethod m, decimal v) =>
            s.Components.Add(new SalaryComponent { OrganizationId = org.Id, SalaryStructureId = s.Id, Name = n, Type = t, Method = m, Value = v });
        Add("Housing allowance", SalaryComponentType.Allowance, CalculationMethod.PercentageOfBasic, 15m);
        Add("Transport allowance", SalaryComponentType.Allowance, CalculationMethod.FixedAmount, 150m);
        Add("Income tax (demo flat rate)", SalaryComponentType.Deduction, CalculationMethod.PercentageOfGross, 10m);
        Add("Pension contribution", SalaryComponentType.Deduction, CalculationMethod.PercentageOfBasic, 5m);
        db.SalaryStructures.Add(s);
        return s;
    }

    private Employee Emp(Organization org, string number, string first, string last, string email, Department dept, JobPosition position,
        Employee? manager, SalaryStructure structure, DateOnly hireDate, EmploymentStatus status = EmploymentStatus.Active)
    {
        var e = new Employee
        {
            OrganizationId = org.Id, EmployeeNumber = number, FirstName = first, LastName = last, WorkEmail = email,
            PhoneNumber = $"+1 555 01{_random.Next(10, 99)}", DateOfBirth = new DateOnly(1985 + _random.Next(0, 15), _random.Next(1, 13), _random.Next(1, 28)),
            AddressLine = $"{_random.Next(1, 999)} Example Avenue", City = "Springfield", Country = "Demo Country",
            HireDate = hireDate, DepartmentId = dept.Id, JobPositionId = position.Id, ManagerId = manager?.Id,
            SalaryStructureId = structure.Id, EmploymentType = EmploymentType.FullTime, Status = status
        };
        e.History.Add(EmploymentHistory.For(e, EmploymentChangeType.Hired, hireDate, null, status.ToString(), "Seed data", null));
        db.Employees.Add(e);
        return e;
    }

    private async Task<Guid> CreateUserAsync(string email, string fullName, Guid? orgId, Guid? employeeId, string[] userRoles, string password)
    {
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), UserName = email, Email = email, EmailConfirmed = true, FullName = fullName,
            OrganizationId = orgId, EmployeeId = employeeId, IsActive = true, LockoutEnabled = true
        };
        IdentityService.Throw(await users.CreateAsync(user, password));
        IdentityService.Throw(await users.AddToRolesAsync(user, userRoles));
        return user.Id;
    }

    private Dictionary<LeaveCategory, LeaveType> SeedLeaveTypes(Organization org)
    {
        var map = new Dictionary<LeaveCategory, LeaveType>();
        void Add(string name, string code, LeaveCategory cat, bool paid, decimal days, bool enforce, decimal carry, int notice, int? maxDays)
        {
            var t = new LeaveType { OrganizationId = org.Id, Name = name, Code = code, Category = cat, IsPaid = paid };
            t.Policy = new LeavePolicy
            {
                OrganizationId = org.Id, LeaveTypeId = t.Id, AnnualAllocationDays = days, EnforceBalance = enforce,
                CarryForwardLimitDays = carry, MinNoticeDays = notice, MaxConsecutiveDays = maxDays, AllowCancellationOfApproved = true
            };
            db.LeaveTypes.Add(t);
            map[cat] = t;
        }
        Add("Annual Leave", "ANNUAL", LeaveCategory.Annual, true, 20m, true, 5m, 1, null);
        Add("Sick Leave", "SICK", LeaveCategory.Sick, true, 10m, true, 0m, 0, 10);
        Add("Casual Leave", "CASUAL", LeaveCategory.Casual, true, 6m, true, 0m, 0, 3);
        Add("Unpaid Leave", "UNPAID", LeaveCategory.Unpaid, false, 0m, false, 0m, 5, 30);
        Add("Parental Leave", "PARENTAL", LeaveCategory.Parental, true, 90m, true, 0m, 30, 90);
        return map;
    }

    private void SeedBalancesAndRequests(Organization org, Employee[] employees, Dictionary<LeaveCategory, LeaveType> types,
        Employee approver, Employee hrApprover)
    {
        var balances = new Dictionary<(Guid, Guid), LeaveBalance>();
        foreach (var e in employees)
        foreach (var t in types.Values)
        {
            var b = new LeaveBalance
            {
                OrganizationId = org.Id, EmployeeId = e.Id, LeaveTypeId = t.Id, Year = Today.Year,
                AllocatedDays = t.Policy!.AnnualAllocationDays, CarriedOverDays = t.Category == LeaveCategory.Annual ? 2m : 0m
            };
            db.LeaveBalances.Add(b);
            balances[(e.Id, t.Id)] = b;
        }

        // A realistic mix of statuses; amounts flow through the same domain rules the API uses.
        var dates = new[] { Today.AddDays(-25), Today.AddDays(-12), Today.AddDays(9), Today.AddDays(16) };
        for (var i = 0; i < employees.Length; i++)
        {
            var e = employees[i];
            if (e.Id == approver.Id) continue;
            var type = i % 3 == 0 ? types[LeaveCategory.Sick] : types[LeaveCategory.Annual];
            var start = WeekdayOnOrAfter(dates[i % dates.Length]);
            if (start.Year != Today.Year) continue;
            var end = WeekdayOnOrAfter(start.AddDays(1));
            if (end.Year != Today.Year) end = start;
            var request = new LeaveRequest
            {
                OrganizationId = org.Id, EmployeeId = e.Id, LeaveTypeId = type.Id, StartDate = start, EndDate = end,
                Days = new DateRange(start, end).CountWorkingDays(), Reason = "Demo leave request"
            };
            var balance = balances[(e.Id, type.Id)];
            balance.Reserve(request.Days, type.Policy!);
            var reviewer = e.ManagerId == approver.Id ? approver : hrApprover;
            if (reviewer.Id == e.Id) reviewer = approver;
            switch (i % 4)
            {
                case 0 or 1 when start < Today:
                    request.Approve(reviewer.Id, Guid.Empty, Now, "Approved (seed)");
                    balance.ConfirmReserved(request.Days);
                    break;
                case 2:
                    request.Reject(reviewer.Id, Guid.Empty, Now, "Project deadline (seed)");
                    balance.ReleaseReserved(request.Days);
                    break;
            }
            if (request.Status != LeaveRequestStatus.PENDING) request.ReviewedByUserId = null;
            db.LeaveRequests.Add(request);
        }
    }

    private void SeedAttendance(Organization org, Employee[] employees)
    {
        // Ten past working days (never today, so the clock-in flow is always available for demos).
        var days = new List<DateOnly>();
        for (var d = Today.AddDays(-1); days.Count < 10; d = d.AddDays(-1))
            if (d.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday) days.Add(d);

        var s = org.Settings;
        foreach (var e in employees)
        foreach (var day in days)
        {
            if (day < e.HireDate || _random.Next(0, 12) == 0) continue; // occasional absence
            var inLocal = s.WorkdayStart.AddMinutes(_random.Next(-20, 35));
            var outLocal = s.WorkdayEnd.AddMinutes(_random.Next(-40, 60));
            var inUtc = Application.Common.OrgClock.ToUtc(day, inLocal, s);
            var outUtc = Application.Common.OrgClock.ToUtc(day, outLocal, s);
            var record = new AttendanceRecord { OrganizationId = org.Id, EmployeeId = e.Id, WorkDate = day, Notes = null };
            record.ApplyCorrection(inUtc, outUtc, inLocal, outLocal, s);
            record.IsAdjusted = false;
            db.AttendanceRecords.Add(record);
        }
    }

    private void SeedOnboarding(Organization org, Employee newHire)
    {
        var record = new OnboardingRecord
        {
            OrganizationId = org.Id, EmployeeId = newHire.Id, StartDate = newHire.HireDate, DueDate = newHire.HireDate.AddDays(14),
            Status = OnboardingStatus.NotStarted
        };
        foreach (var title in OnboardingRecord.DefaultTasks) record.AddTask(title, record.DueDate);
        record.CompleteTask(record.Tasks.First().Id, Guid.Empty, Now, "Seeded as completed");
        db.OnboardingRecords.Add(record);
    }

    private void SeedPayroll(Organization org, Employee[] employees, PayrollStatus finalStatus)
    {
        var lastMonth = new DateOnly(Today.Year, Today.Month, 1).AddMonths(-1);
        var period = new PayrollPeriod
        {
            OrganizationId = org.Id, Name = $"{lastMonth:MMMM yyyy}", StartDate = lastMonth, EndDate = lastMonth.AddMonths(1).AddDays(-1),
            PayDate = lastMonth.AddMonths(1).AddDays(-1),
            Status = finalStatus == PayrollStatus.PAID ? PayrollPeriodStatus.Closed : PayrollPeriodStatus.Processing
        };
        db.PayrollPeriods.Add(period);

        var structures = db.ChangeTracker.Entries<SalaryStructure>().Select(x => x.Entity).Where(x => x.OrganizationId == org.Id).ToDictionary(x => x.Id);
        foreach (var e in employees.Where(e => e.HireDate <= period.EndDate && e.SalaryStructureId.HasValue))
        {
            var structure = structures[e.SalaryStructureId!.Value];
            var result = PayrollCalculator.Calculate(new PayrollCalculationInput(structure.BasicSalary,
                structure.Components.Select(c => new PayrollComponentInput(c.Name, c.Type, c.Method, c.Value)).ToList(),
                0m, org.Settings.StandardWorkingDaysPerMonth, org.Settings.DeductUnpaidLeaveInPayroll));
            var record = new PayrollRecord
            {
                OrganizationId = org.Id, PayrollPeriodId = period.Id, EmployeeId = e.Id, SalaryStructureId = structure.Id, CurrencyCode = structure.CurrencyCode
            };
            record.ApplyCalculation(result, Now);
            if (finalStatus is PayrollStatus.APPROVED or PayrollStatus.PAID) record.Approve(Guid.NewGuid(), null, Now);
            if (finalStatus == PayrollStatus.PAID) record.MarkPaid($"SIM-SEED-{e.EmployeeNumber}", Now);
            db.PayrollRecords.Add(record);
        }
    }

    private void SeedPolicies(Organization org, Employee[] employees)
    {
        var conduct = new CompanyPolicy
        {
            OrganizationId = org.Id, Title = "Code of Conduct", Code = "CONDUCT", Category = "Ethics", RequiresAcknowledgment = true,
            Content = "All employees are expected to act with integrity, respect colleagues and protect company and customer information. (Demo content.)"
        };
        conduct.Publish(Now.AddDays(-20), Today.AddDays(10));
        var remote = new CompanyPolicy
        {
            OrganizationId = org.Id, Title = "Remote Work Policy", Code = "REMOTE", Category = "Workplace", RequiresAcknowledgment = true,
            Content = "Employees may work remotely up to three days per week with manager approval. (Demo content.)"
        };
        remote.Publish(Now.AddDays(-5), Today.AddDays(2));
        var privacy = new CompanyPolicy
        {
            OrganizationId = org.Id, Title = "Data Protection Policy", Code = "DATA-PROT", Category = "Security", RequiresAcknowledgment = true,
            Content = "Draft: rules for handling personal data. (Demo content.)"
        };
        db.CompanyPolicies.AddRange(conduct, remote, privacy);
        foreach (var e in employees.Take(employees.Length / 2))
            db.PolicyAcknowledgments.Add(conduct.Acknowledge(e, Now.AddDays(-10), false));
    }

    private void SeedReviews(Organization org, Employee reviewer, Employee[] reviewees)
    {
        var cycle = new PerformanceReviewCycle
        {
            OrganizationId = org.Id, Name = $"{Today.Year} Annual Review", StartDate = new DateOnly(Today.Year, 1, 1),
            EndDate = new DateOnly(Today.Year, 12, 31), SelfAssessmentDueDate = Today.AddDays(14), ManagerReviewDueDate = Today.AddDays(28)
        };
        cycle.Activate();
        db.PerformanceReviewCycles.Add(cycle);
        for (var i = 0; i < reviewees.Length; i++)
        {
            var review = new PerformanceReview { OrganizationId = org.Id, CycleId = cycle.Id, EmployeeId = reviewees[i].Id, ReviewerEmployeeId = reviewer.Id };
            var scores = PerformanceReview.Categories.ToDictionary(c => c, _ => _random.Next(3, 6));
            if (i == 0)
            {
                review.SubmitSelfAssessment(scores, "I delivered the payments service migration. (seed)", Now.AddDays(-3));
            }
            else if (i == 1)
            {
                review.SubmitSelfAssessment(scores, "Mentored two new engineers. (seed)", Now.AddDays(-6));
                review.SubmitManagerReview(reviewer.Id, scores, "Consistently strong technical leadership. (seed)", Now.AddDays(-2));
                review.Approve(Guid.Empty, Now.AddDays(-1));
                review.ApprovedByUserId = null;
            }
            db.PerformanceReviews.Add(review);
        }
    }

    private static DateOnly WeekdayOnOrAfter(DateOnly d)
    {
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
        return d;
    }
}
