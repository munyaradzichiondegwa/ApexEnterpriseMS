using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.API.Services;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ApexERP.Tests;

public sealed class OrganisationHierarchyIntegrationTests
{
    private sealed class NoopEmailDeliveryService : IEmailDeliveryService
    {
        public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private static OrganisationManagementController Controller(ApexErpDbContext db, Guid companyId, Guid tenantId, Guid? userId = null)
    {
        var claims = new[]
        {
            new Claim("company_id", companyId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("sub", (userId ?? Guid.NewGuid()).ToString()),
            new Claim(ClaimTypes.Role, "Administrator")
        };
        var controller = new OrganisationManagementController(db, new NoopEmailDeliveryService(), new AuditService(db));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "integration-test")) }
        };
        return controller;
    }

    private static async Task<(Guid TenantId, Company Company)> SeedCompanyAsync(TestDb db)
    {
        await using var ctx = db.NewContext(null);
        var tenant = new CustomerOrganisation { Name = "Hierarchy tenant" };
        var company = new Company
        {
            TenantId = tenant.Id, Name = "Hierarchy company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        ctx.CustomerOrganisations.Add(tenant);
        ctx.Companies.Add(company);
        await ctx.SaveChangesAsync();
        return (tenant.Id, company);
    }

    [PostgresFact]
    public async Task Scheduled_jobs_execute_with_the_company_and_tenant_context_of_each_job()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = new CustomerOrganisation { Name = "Scheduler tenant A" };
        var tenantB = new CustomerOrganisation { Name = "Scheduler tenant B" };
        var companyA = new Company { TenantId = tenantA.Id, Name = "Scheduler A", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        var companyB = new Company { TenantId = tenantB.Id, Name = "Scheduler B", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(tenantA, tenantB);
            seed.Companies.AddRange(companyA, companyB);
            await seed.SaveChangesAsync();
        }

        var observed = new List<(Guid? CompanyId, Guid? TenantId)>();
        var services = new ServiceCollection();
        services.AddScoped<ApexErpDbContext>(_ => db.NewContext(null));
        using var provider = services.BuildServiceProvider();
        var job = new JobDefinition("tenant-context.probe", "Tenant context probe", _ => "same-run",
            (sp, _, _) =>
            {
                var context = sp.GetRequiredService<ApexErpDbContext>();
                observed.Add((context.CurrentCompanyId, context.CurrentTenantId));
                return Task.FromResult("context observed");
            });

        Assert.Equal(1, await ScheduledJobs.RunDueForCompanyAsync(provider, companyA.Id,
            new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc), new[] { job }));
        Assert.Equal(1, await ScheduledJobs.RunDueForCompanyAsync(provider, companyB.Id,
            new DateTime(2026, 11, 27, 12, 0, 0, DateTimeKind.Utc), new[] { job }));

        Assert.Equal(new (Guid? CompanyId, Guid? TenantId)[] { (companyA.Id, tenantA.Id), (companyB.Id, tenantB.Id) }, observed);
        await using var verify = db.NewContext(null);
        var executions = await verify.JobExecutions.IgnoreQueryFilters().Where(x => x.JobCode == job.Code).ToListAsync();
        Assert.Equal(2, executions.Count);
        Assert.All(executions, x => Assert.Equal("Succeeded", x.Status));
        Assert.Equal(new[] { companyA.Id, companyB.Id }.OrderBy(x => x),
            executions.Select(x => x.CompanyId).OrderBy(x => x));
    }

    [PostgresFact]
    public async Task Parent_company_cannot_be_deactivated_while_active_subsidiaries_remain()
    {
        await using var db = await TestDb.CreateAsync();
        var (tenantId, parent) = await SeedCompanyAsync(db);
        var child = new Company
        {
            TenantId = tenantId, Name = "Subsidiary", BaseCurrency = "USD",
            FunctionalCurrency = "USD", ParentCompanyId = parent.Id
        };
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(child);
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(child.Id);
        var api = Controller(ctx, child.Id, tenantId);
        var result = await api.DeactivateCompany(parent.Id, CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.True(await ctx.Companies.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == parent.Id && x.TenantId == tenantId && x.IsActive));
    }

    [PostgresFact]
    public async Task Cost_centre_branch_assignments_remain_consistent_across_parent_child_hierarchy()
    {
        await using var db = await TestDb.CreateAsync();
        var (tenantId, company) = await SeedCompanyAsync(db);
        var branch = new OrganisationalBranch { CompanyId = company.Id, Code = "HQ", Name = "Head office" };
        var parent = new CostCentre
        {
            CompanyId = company.Id, Code = "ROOT", Name = "Root", BranchId = branch.Id
        };
        var child = new CostCentre
        {
            CompanyId = company.Id, Code = "CHILD", Name = "Child",
            ParentId = parent.Id, BranchId = branch.Id
        };
        await using (var seed = db.NewContext(company.Id))
        {
            seed.OrganisationalBranches.Add(branch);
            seed.CostCentres.AddRange(parent, child);
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(company.Id);
        var api = Controller(ctx, company.Id, tenantId);
        var mismatchedCreate = await api.CreateCostCentre(company.Id,
            new CreateCostCentreRequest("BAD", "Mismatched child", parent.Id, null), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(mismatchedCreate);

        var mismatchedParentUpdate = await api.UpdateCostCentre(company.Id, parent.Id,
            new UpdateCostCentreRequest("ROOT", "Root", null, null), CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(mismatchedParentUpdate);

        var preservedParent = await ctx.CostCentres.SingleAsync(x => x.Id == parent.Id);
        Assert.Equal(branch.Id, preservedParent.BranchId);
    }

    [PostgresFact]
    public async Task Branch_updates_reject_cycles_and_deactivation_respects_active_children()
    {
        await using var db = await TestDb.CreateAsync();
        var (tenantId, company) = await SeedCompanyAsync(db);
        var root = new OrganisationalBranch { CompanyId = company.Id, Code = "ROOT", Name = "Root" };
        var child = new OrganisationalBranch { CompanyId = company.Id, Code = "CHILD", Name = "Child", ParentBranchId = root.Id };
        await using (var seed = db.NewContext(company.Id))
        {
            seed.OrganisationalBranches.AddRange(root, child);
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(company.Id);
        var api = Controller(ctx, company.Id, tenantId);
        var cyclic = await api.UpdateBranch(company.Id, root.Id,
            new UpdateBranchRequest("ROOT", "Root", child.Id), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(cyclic);

        var updated = await api.UpdateBranch(company.Id, child.Id,
            new UpdateBranchRequest("CHILD-2", "Child updated", root.Id), CancellationToken.None);
        Assert.IsType<OkObjectResult>(updated);

        var blocked = await api.DeactivateBranch(company.Id, root.Id, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(blocked);

        var deactivatedChild = await api.DeactivateBranch(company.Id, child.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(deactivatedChild);
    }

    [PostgresFact]
    public async Task Department_and_cost_centre_updates_validate_company_branch_and_live_dependencies()
    {
        await using var db = await TestDb.CreateAsync();
        var (tenantId, company) = await SeedCompanyAsync(db);
        var otherCompanyId = Guid.NewGuid();
        var branch = new OrganisationalBranch { CompanyId = company.Id, Code = "HQ", Name = "Head office" };
        var foreignBranch = new OrganisationalBranch { CompanyId = otherCompanyId, Code = "EXT", Name = "Foreign branch" };
        var centre = new CostCentre { CompanyId = company.Id, Code = "OPS", Name = "Operations", BranchId = branch.Id };
        var department = new Department
        {
            CompanyId = company.Id, Name = "Operations", BranchId = branch.Id,
            CostCentreId = centre.Id, IsActive = true
        };
        var employee = new Employee
        {
            CompanyId = company.Id, EmployeeNo = "E-001", FirstName = "Test", LastName = "Employee",
            StartDate = DateTime.UtcNow.Date, BasicSalary = 100m, DepartmentId = department.Id, IsActive = true
        };
        await using (var seed = db.NewContext(company.Id))
        {
            seed.OrganisationalBranches.Add(branch);
            seed.CostCentres.Add(centre);
            seed.Departments.Add(department);
            seed.Employees.Add(employee);
            await seed.SaveChangesAsync();
        }
        await using (var foreignSeed = db.NewContext(otherCompanyId))
        {
            foreignSeed.Companies.Add(new Company { Id = otherCompanyId, Name = "Other company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            foreignSeed.OrganisationalBranches.Add(foreignBranch);
            await foreignSeed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(company.Id);
        var api = Controller(ctx, company.Id, tenantId);

        var crossCompanyBranch = await api.UpdateDepartment(company.Id, department.Id,
            new UpdateDepartmentRequest("Operations", foreignBranch.Id, centre.Id), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(crossCompanyBranch);

        var activeEmployeeBlock = await api.DeactivateDepartment(company.Id, department.Id, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(activeEmployeeBlock);

        var selfParent = await api.UpdateCostCentre(company.Id, centre.Id,
            new UpdateCostCentreRequest("OPS", "Operations", centre.Id, branch.Id), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(selfParent);

        var departmentUpdate = await api.UpdateDepartment(company.Id, department.Id,
            new UpdateDepartmentRequest("Operations & Support", branch.Id, centre.Id), CancellationToken.None);
        Assert.IsType<OkObjectResult>(departmentUpdate);

        var costCentreBlock = await api.DeactivateCostCentre(company.Id, centre.Id, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(costCentreBlock);

        var employeeRow = await ctx.Employees.SingleAsync(x => x.Id == employee.Id);
        employeeRow.IsActive = false;
        await ctx.SaveChangesAsync();
        var departmentDeactivated = await api.DeactivateDepartment(company.Id, department.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(departmentDeactivated);

        var costCentreDeactivated = await api.DeactivateCostCentre(company.Id, centre.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(costCentreDeactivated);
    }


    [PostgresFact]
    public async Task Zimbabwe_tax_profile_update_writes_masked_before_and_after_values_to_audit_log()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedCompanyAsync(db);
        var userId = Guid.NewGuid();
        await using var ctx = db.NewContext(seeded.Company.Id, userId, seeded.TenantId);
        var controller = Controller(ctx, seeded.Company.Id, seeded.TenantId);

        var result = await controller.UpdateZimbabweTaxProfile(
            seeded.Company.Id, new UpdateZimbabweTaxProfileRequest("1234567890"), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        var audit = await ctx.AuditLogs.SingleAsync(x =>
            x.CompanyId == seeded.Company.Id &&
            x.Action == "Company.ZimbabweTaxProfileUpdated" &&
            x.EntityId == seeded.Company.Id);
        Assert.Contains("***7890", audit.AfterValueJson);
        Assert.DoesNotContain("1234567890", audit.AfterValueJson);
        Assert.DoesNotContain("1234567890", audit.BeforeValueJson);
    }

    [PostgresFact]
    public async Task Deployment_profile_preview_and_application_are_validated_tenant_scoped_and_audited()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedCompanyAsync(db);
        var profile = new DeploymentProfile
        {
            Code = "TEST_SME", Name = "Test SME", Sector = "COMMERCIAL",
            ConfigurationJson = """{"features":["general-ledger","accounts-payable"],"reportingFramework":"IFRS","multiEntity":false,"multiCurrency":true,"approvalWorkflow":"standard"}"""
        };
        var onboarding = new TenantOnboarding { TenantId = seeded.TenantId };
        var plan = new SubscriptionPlan
        {
            Code = "PROFILE_TEST", Name = "Profile test", MaxSeats = 10, MaxCompanies = 5,
            ModuleCodesJson = "[\"*\"]", Currency = "USD", IsActive = true
        };
        var userId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.DeploymentProfiles.Add(profile);
            seed.TenantOnboardings.Add(onboarding);
            seed.SubscriptionPlans.Add(plan);
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = seeded.TenantId, PlanId = plan.Id, Status = "Active",
                StartsAt = DateTime.UtcNow, CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30)
            });
            var adminRole = new Role
            {
                CompanyId = seeded.Company.Id, Name = "Administrator", IsSystemRole = true,
                PermissionsJson = "[\"*\"]"
            };
            seed.Roles.Add(adminRole);
            seed.Users.Add(new User
            {
                Id = userId, CompanyId = seeded.Company.Id, RoleId = adminRole.Id,
                Email = "deployment-profile-admin@example.test", PasswordHash = "test-only",
                FirstName = "Profile", LastName = "Administrator", IsActive = true
            });
            var existingCompany = await seed.Companies.IgnoreQueryFilters()
                .SingleAsync(x => x.Id == seeded.Company.Id);
            existingCompany.Sector = "FINANCIAL_SERVICES";
            existingCompany.IsPublicSectorEntity = true;
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(seeded.Company.Id, userId, seeded.TenantId);
        var api = Controller(ctx, seeded.Company.Id, seeded.TenantId, userId);

        var preview = await api.PreviewDeploymentProfile(profile.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(preview);

        var applied = await api.UpdateOnboarding(
            new UpdateOnboardingRequest(new[] { "organisation" }, profile.Id), CancellationToken.None);
        Assert.IsType<OkObjectResult>(applied);
        var appliedOnboarding = await ctx.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId);
        Assert.Equal(1, appliedOnboarding.AppliedDeploymentProfileVersion);
        var firstConfigurationHash = appliedOnboarding.AppliedDeploymentProfileConfigurationSha256;
        Assert.Matches("^[A-F0-9]{64}$", firstConfigurationHash!);
        Assert.NotNull(appliedOnboarding.AppliedDeploymentProfileAt);
        var preservedCompany = await ctx.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == seeded.Company.Id);
        Assert.Equal("FINANCIAL_SERVICES", preservedCompany.Sector);
        Assert.True(preservedCompany.IsPublicSectorEntity);

        var audit = await ctx.PlatformAuditEvents.IgnoreQueryFilters().SingleAsync(x =>
            x.TenantId == seeded.TenantId && x.Action == "Tenant.DeploymentProfileApplied");
        Assert.Equal(userId, audit.ActorUserId);
        Assert.Equal(profile.Id.ToString(), audit.TargetId);
        Assert.Contains("configurationSha256", audit.DetailsJson);
        Assert.DoesNotContain("general-ledger", audit.DetailsJson);

        var reapplied = await api.UpdateOnboarding(
            new UpdateOnboardingRequest(new[] { "organisation" }, profile.Id), CancellationToken.None);
        Assert.IsType<OkObjectResult>(reapplied);
        Assert.Equal(appliedOnboarding.AppliedDeploymentProfileAt,
            (await ctx.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId)).AppliedDeploymentProfileAt);
        Assert.Equal(1, await ctx.PlatformAuditEvents.IgnoreQueryFilters()
            .CountAsync(x => x.TenantId == seeded.TenantId && x.Action == "Tenant.DeploymentProfileApplied"));

        // A later immutable profile version is opt-in. Existing tenants stay pinned
        // to v1 until they explicitly select and apply v2.
        var versionTwo = new DeploymentProfile
        {
            Code = profile.Code, Name = profile.Name, Sector = profile.Sector,
            ConfigurationJson = """{"features":["general-ledger","accounts-payable","accounts-receivable"],"reportingFramework":"IFRS","multiEntity":false,"multiCurrency":true,"approvalWorkflow":"standard"}""",
            Version = 2, ConfigurationSchemaVersion = 1
        };
        ctx.DeploymentProfiles.Add(versionTwo);
        await ctx.SaveChangesAsync();
        Assert.Equal(1, (await ctx.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId)).AppliedDeploymentProfileVersion);
        var versionTwoApplied = await api.UpdateOnboarding(
            new UpdateOnboardingRequest(new[] { "organisation" }, versionTwo.Id), CancellationToken.None);
        Assert.IsType<OkObjectResult>(versionTwoApplied);
        var afterVersionTwo = await ctx.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId);
        Assert.Equal(2, afterVersionTwo.AppliedDeploymentProfileVersion);
        Assert.NotEqual(firstConfigurationHash, afterVersionTwo.AppliedDeploymentProfileConfigurationSha256);
        Assert.Equal(2, await ctx.PlatformAuditEvents.IgnoreQueryFilters()
            .CountAsync(x => x.TenantId == seeded.TenantId && x.Action == "Tenant.DeploymentProfileApplied"));

        var created = await api.CreateCompany(
            new CreateLegalCompanyRequest("New subsidiary", null), CancellationToken.None);
        Assert.IsType<CreatedAtActionResult>(created);
        var newCompany = await ctx.Companies.IgnoreQueryFilters()
            .SingleAsync(x => x.TenantId == seeded.TenantId && x.Name == "New subsidiary");
        Assert.Equal("COMMERCIAL", newCompany.Sector);
        Assert.False(newCompany.IsPublicSectorEntity);
    }

    [PostgresFact]
    public async Task Invalid_deployment_profile_configuration_fails_closed_without_changing_tenant_state()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedCompanyAsync(db);
        var profile = new DeploymentProfile
        {
            Code = "INVALID_PROFILE", Name = "Invalid profile", Sector = "COMMERCIAL",
            ConfigurationJson = """{"features":["general-ledger","general-ledger"],"multiEntity":"yes"}"""
        };
        await using (var seed = db.NewContext(null))
        {
            seed.DeploymentProfiles.Add(profile);
            seed.TenantOnboardings.Add(new TenantOnboarding { TenantId = seeded.TenantId });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(seeded.Company.Id, Guid.NewGuid(), seeded.TenantId);
        var api = Controller(ctx, seeded.Company.Id, seeded.TenantId);
        var result = await api.UpdateOnboarding(
            new UpdateOnboardingRequest(new[] { "organisation" }, profile.Id), CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Null((await ctx.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId)).DeploymentProfileId);
        Assert.Null((await ctx.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == seeded.Company.Id)).Sector);
        Assert.Empty(await ctx.PlatformAuditEvents.IgnoreQueryFilters()
            .Where(x => x.TenantId == seeded.TenantId && x.Action == "Tenant.DeploymentProfileApplied").ToListAsync());
    }

    [Fact]
    public void Jurisdiction_currency_codes_require_three_ascii_letters()
    {
        Assert.True(OrganisationManagementController.IsThreeLetterCurrencyCode("USD"));
        Assert.True(OrganisationManagementController.IsThreeLetterCurrencyCode("ZWG"));
        Assert.False(OrganisationManagementController.IsThreeLetterCurrencyCode("US"));
        Assert.False(OrganisationManagementController.IsThreeLetterCurrencyCode("US1"));
        Assert.False(OrganisationManagementController.IsThreeLetterCurrencyCode(" U "));
    }

    [Fact]
    public void Jurisdiction_timezone_must_be_recognized_by_the_runtime()
    {
        Assert.True(OrganisationManagementController.IsValidTimeZoneId("Africa/Harare"));
        Assert.False(OrganisationManagementController.IsValidTimeZoneId("Mars/Olympus_Mons"));
        Assert.False(OrganisationManagementController.IsValidTimeZoneId(" "));
    }



    [PostgresFact]
    public async Task Non_administrator_cannot_create_a_legal_company_and_no_tenant_state_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var (tenantId, company) = await SeedCompanyAsync(db);
        var actorId = Guid.NewGuid();
        await using var context = db.NewContext(company.Id, actorId, tenantId);
        var controller = Controller(context, company.Id, tenantId, actorId);
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("company_id", company.Id.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("sub", actorId.ToString()),
            new Claim(ClaimTypes.Role, "User")
        }, "integration-test"));

        var result = await controller.CreateCompany(
            new CreateLegalCompanyRequest("Unauthorised subsidiary", RegistrationNo: null, Currency: "ZWG"),
            CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Equal(1, await context.Companies.IgnoreQueryFilters().CountAsync(x => x.TenantId == tenantId));
        Assert.Empty(await context.AuditLogs.IgnoreQueryFilters()
            .Where(x => x.CompanyId == company.Id).ToListAsync());
    }

}
