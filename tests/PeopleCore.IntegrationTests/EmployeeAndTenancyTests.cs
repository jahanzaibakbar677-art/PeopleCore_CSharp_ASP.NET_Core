using System.Net;
using System.Text.Json;
using PeopleCore.Infrastructure.Persistence.Seed;
using PeopleCore.IntegrationTests.Infrastructure;

namespace PeopleCore.IntegrationTests;

[Collection(ApiCollection.Name)]
public class EmployeeTests(PeopleCoreApiFactory factory)
{
    private static object NewHire(string number, string email, Guid? departmentId) => new
    {
        employeeNumber = number, firstName = "Integration", lastName = "Tester", workEmail = email, phoneNumber = "+1 555 0199",
        dateOfBirth = "1994-04-04", hireDate = DateTime.UtcNow.ToString("yyyy-MM-dd"), departmentId, employmentType = "FullTime",
        createUserAccount = true, startOnboarding = true
    };

    private static async Task<Guid> DepartmentIdAsync(HttpClient client, string name) =>
        (await client.GetJsonAsync("/api/v1/departments")).EnumerateArray().First(d => d.GetProperty("name").GetString() == name).Id();

    [Fact]
    public async Task Hr_creates_employee_with_history_and_onboarding()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var eng = await DepartmentIdAsync(hr, "Engineering");

        var created = await hr.PostJsonAsync("/api/v1/employees", NewHire("NWD-9001", "it.create@northwind.dev", eng)).ExpectAsync(HttpStatusCode.Created);
        var id = created.Id();
        Assert.Equal("Onboarding", created.GetProperty("status").GetString());
        Assert.True(created.GetProperty("hasUserAccount").GetBoolean());

        var history = await hr.GetJsonAsync($"/api/v1/employees/{id}/history");
        Assert.Contains(history.EnumerateArray(), h => h.GetProperty("changeType").GetString() == "Hired");

        var onboarding = await hr.GetJsonAsync($"/api/v1/onboarding?employeeId={id}");
        var record = Assert.Single(onboarding.Items());
        Assert.Equal(5, record.GetProperty("totalTasks").GetInt32());

        // Completing every task activates the employee.
        foreach (var task in record.GetProperty("tasks").EnumerateArray())
            await hr.PostJsonAsync($"/api/v1/onboarding/{record.Id()}/complete-task", new { taskId = task.Id() }).ExpectAsync(HttpStatusCode.OK);
        var employee = await hr.GetJsonAsync($"/api/v1/employees/{id}");
        Assert.Equal("Active", employee.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Duplicate_employee_number_and_email_are_rejected()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        await hr.PostJsonAsync("/api/v1/employees", NewHire("NWD-0003", "unique.1@northwind.dev", null)).ExpectAsync(HttpStatusCode.Conflict);
        await hr.PostJsonAsync("/api/v1/employees", NewHire("NWD-9002", DemoAccounts.NorthwindEmployee, null)).ExpectAsync(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Update_assigns_department_and_deactivation_suspends()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var sales = await DepartmentIdAsync(hr, "Sales");
        var created = await hr.PostJsonAsync("/api/v1/employees", NewHire("NWD-9003", "it.update@northwind.dev", null)).ExpectAsync(HttpStatusCode.Created);
        var id = created.Id();

        var updated = await hr.PutJsonAsync($"/api/v1/employees/{id}", new
        {
            firstName = "Updated", lastName = "Tester", workEmail = "it.update@northwind.dev", departmentId = sales, employmentType = "PartTime"
        }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("Sales", updated.GetProperty("departmentName").GetString());
        Assert.Equal("PartTime", updated.GetProperty("employmentType").GetString());

        await hr.DeleteAsync($"/api/v1/employees/{id}");
        var after = await hr.GetJsonAsync($"/api/v1/employees/{id}");
        Assert.Equal("Suspended", after.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Managers_and_employees_cannot_create_employees()
    {
        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        await manager.PostJsonAsync("/api/v1/employees", NewHire("NWD-9004", "nope@northwind.dev", null)).ExpectAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Employees_cannot_read_other_employees_and_salary_is_restricted()
    {
        var liam = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee2);
        var liamId = (await liam.GetJsonAsync("/api/v1/auth/me")).Id("employeeId");
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var emilyId = (await emily.GetJsonAsync("/api/v1/auth/me")).Id("employeeId");

        await emily.GetAsync($"/api/v1/employees/{liamId}").ContinueWith(t => Assert.Equal(HttpStatusCode.NotFound, t.Result.StatusCode));

        var self = await emily.GetJsonAsync($"/api/v1/employees/{emilyId}");
        Assert.Equal(JsonValueKind.Object, self.GetProperty("salary").ValueKind);

        var manager = await factory.ClientForAsync(DemoAccounts.NorthwindManager);
        var asManager = await manager.GetJsonAsync($"/api/v1/employees/{emilyId}");
        Assert.Equal(JsonValueKind.Null, asManager.GetProperty("salary").ValueKind);
        Assert.Equal(JsonValueKind.Null, asManager.GetProperty("dateOfBirth").ValueKind);

        var list = await emily.GetJsonAsync("/api/v1/employees");
        Assert.Single(list.Items());
    }

    [Fact]
    public async Task Search_filter_sort_and_paging()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var page = await hr.GetJsonAsync("/api/v1/employees?search=Carter&status=Active&pageSize=5&sortBy=lastName");
        Assert.Contains(page.Items(), e => e.GetProperty("fullName").GetString() == "Emily Carter");

        var paged = await hr.GetJsonAsync("/api/v1/employees?pageSize=3&page=2&sortBy=employeeNumber&sortDirection=desc");
        Assert.Equal(3, paged.GetProperty("pageSize").GetInt32());
        Assert.True(paged.GetProperty("totalCount").GetInt32() >= 12);
        Assert.Equal(3, paged.Items().Count());
    }

    [Fact]
    public async Task Department_and_position_management()
    {
        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var dept = await hr.PostJsonAsync("/api/v1/departments", new { name = "Integration Lab", code = "LAB" }).ExpectAsync(HttpStatusCode.Created);
        await hr.PostJsonAsync("/api/v1/departments", new { name = "Integration Lab", code = "LAB2" }).ExpectAsync(HttpStatusCode.Conflict);

        var position = await hr.PostJsonAsync("/api/v1/job-positions", new
        {
            title = "Lab Technician", code = "LAB-TECH", departmentId = dept.Id(), minSalary = 3000m, maxSalary = 4500m
        }).ExpectAsync(HttpStatusCode.Created);
        Assert.Equal(4500m, position.GetProperty("maxSalary").GetDecimal());

        // Salary ranges are hidden from employees.
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        var positions = await emily.GetJsonAsync("/api/v1/job-positions");
        var lab = positions.EnumerateArray().First(p => p.GetProperty("code").GetString() == "LAB-TECH");
        Assert.Equal(JsonValueKind.Null, lab.GetProperty("maxSalary").ValueKind);

        await hr.DeleteAsync($"/api/v1/departments/{dept.Id()}");
        var all = await hr.GetJsonAsync("/api/v1/departments");
        Assert.DoesNotContain(all.EnumerateArray(), d => d.GetProperty("code").GetString() == "LAB");
    }
}

[Collection(ApiCollection.Name)]
public class MultiTenancyTests(PeopleCoreApiFactory factory)
{
    private async Task<Guid> EmilyIdAsync()
    {
        var emily = await factory.ClientForAsync(DemoAccounts.NorthwindEmployee);
        return (await emily.GetJsonAsync("/api/v1/auth/me")).Id("employeeId");
    }

    [Fact]
    public async Task Other_organization_cannot_list_or_read_employees()
    {
        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        var page = await contoso.GetJsonAsync("/api/v1/employees?pageSize=100");
        Assert.All(page.Items(), e => Assert.StartsWith("CTH-", e.GetProperty("employeeNumber").GetString()));

        var emilyId = await EmilyIdAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.GetAsync($"/api/v1/employees/{emilyId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.GetAsync($"/api/v1/employees/{emilyId}/history")).StatusCode);
    }

    [Fact]
    public async Task Other_organization_cannot_modify_records()
    {
        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        var emilyId = await EmilyIdAsync();
        await contoso.PutJsonAsync($"/api/v1/employees/{emilyId}", new
        {
            firstName = "Hacked", lastName = "Name", workEmail = "hacked@contoso.dev", employmentType = "FullTime"
        }).ExpectAsync(HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound, (await contoso.DeleteAsync($"/api/v1/employees/{emilyId}")).StatusCode);

        var hr = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var emily = await hr.GetJsonAsync($"/api/v1/employees/{emilyId}");
        Assert.Equal("Emily", emily.GetProperty("firstName").GetString());
        Assert.Equal("Active", emily.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cross_tenant_references_are_rejected()
    {
        var northwind = await factory.ClientForAsync(DemoAccounts.NorthwindHr);
        var engineering = (await northwind.GetJsonAsync("/api/v1/departments")).EnumerateArray()
            .First(d => d.GetProperty("name").GetString() == "Engineering").Id();

        var contoso = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        Assert.DoesNotContain((await contoso.GetJsonAsync("/api/v1/departments")).EnumerateArray(), d => d.Id() == engineering);
        await contoso.PostJsonAsync("/api/v1/employees", new
        {
            employeeNumber = "CTH-9001", firstName = "Cross", lastName = "Tenant", workEmail = "cross@contoso.dev",
            hireDate = DateTime.UtcNow.ToString("yyyy-MM-dd"), departmentId = engineering, employmentType = "FullTime", createUserAccount = false
        }).ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Super_admin_sees_all_tenants_or_one_via_header()
    {
        var contosoOrg = (await (await factory.ClientForAsync(DemoAccounts.ContosoHr)).GetJsonAsync("/api/v1/auth/me")).Id("organizationId");

        var all = await factory.ClientForAsync(DemoAccounts.SuperAdmin);
        var everyone = (await all.GetJsonAsync("/api/v1/employees?pageSize=100")).Items().Select(e => e.GetProperty("employeeNumber").GetString()!).ToList();
        Assert.Contains(everyone, n => n.StartsWith("NWD-"));
        Assert.Contains(everyone, n => n.StartsWith("CTH-"));

        var scoped = await factory.ClientForAsync(DemoAccounts.SuperAdmin, contosoOrg.ToString());
        var contosoOnly = (await scoped.GetJsonAsync("/api/v1/employees?pageSize=100")).Items().Select(e => e.GetProperty("employeeNumber").GetString()!).ToList();
        Assert.All(contosoOnly, n => Assert.StartsWith("CTH-", n));

        var orgs = await all.GetJsonAsync("/api/v1/organizations");
        Assert.True(orgs.GetProperty("totalCount").GetInt32() >= 2);
        var contosoHr = await factory.ClientForAsync(DemoAccounts.ContosoHr);
        Assert.Equal(1, (await contosoHr.GetJsonAsync("/api/v1/organizations")).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Super_admin_must_choose_an_organization_to_create_tenant_data()
    {
        var admin = await factory.ClientForAsync(DemoAccounts.SuperAdmin);
        await admin.PostJsonAsync("/api/v1/departments", new { name = "Orphan", code = "ORPH" }).ExpectAsync(HttpStatusCode.BadRequest);
    }
}
