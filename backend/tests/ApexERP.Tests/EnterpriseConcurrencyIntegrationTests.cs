using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

/// <summary>
/// PostgreSQL concurrency acceptance for the transaction-scoped locks protecting
/// group hierarchy changes, exception state transitions and IPSAS budget versioning.
/// Each competing operation uses a separate DbContext/connection, as it would across API requests.
/// </summary>
public sealed class EnterpriseConcurrencyIntegrationTests
{
    [PostgresFact]
    public async Task Concurrent_group_moves_cannot_create_a_hierarchy_cycle()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Group concurrency tenant", IsActive = true
            });
            seed.Companies.AddRange(
                new Company { Id = companyA, TenantId = tenantId, Name = "Group A", IsActive = true },
                new Company { Id = companyB, TenantId = tenantId, Name = "Group B", IsActive = true });
            // Both proposed moves must be individually valid before they race; the reciprocal
            // linked-customer records represent each parent's recorded consent.
            seed.Customers.AddRange(
                new Customer
                {
                    CompanyId = companyA, LinkedCompanyId = companyB, Code = "A-LINK-B",
                    Name = "Company A linked company B", Currency = "USD", IsActive = true
                },
                new Customer
                {
                    CompanyId = companyB, LinkedCompanyId = companyA, Code = "B-LINK-A",
                    Name = "Company B linked company A", Currency = "USD", IsActive = true
                });
            await seed.SaveChangesAsync();
        }

        async Task<bool> MoveAsync(Guid callerCompanyId, Guid targetCompanyId, Guid newParentId)
        {
            await using var context = db.NewContext(callerCompanyId, tenantId: tenantId);
            var scope = new GroupScopeService(context);
            return await context.InTransactionAsync(async token =>
            {
                await context.AcquireTransactionLockAsync($"group-structure:{tenantId:N}", token);
                var problem = await scope.ValidateStructureChangeAsync(
                    callerCompanyId, targetCompanyId, newParentId, token);
                if (problem != null) return false;

                var company = await context.Companies.SingleAsync(x => x.Id == targetCompanyId, token);
                var previousParent = company.ParentCompanyId;
                company.ParentCompanyId = newParentId;
                company.OwnershipPercentage = 100m;
                new AuditService(context).Record(callerCompanyId, Guid.NewGuid(),
                    "Group.StructureChanged", "Group", nameof(Company), company.Id,
                    new { ParentCompanyId = previousParent },
                    new { company.ParentCompanyId, company.OwnershipPercentage });
                await context.SaveChangesAsync(token);
                return true;
            });
        }

        var outcomes = await Task.WhenAll(
            MoveAsync(companyA, companyA, companyB),
            MoveAsync(companyB, companyB, companyA));

        Assert.Single(outcomes.Where(x => x));
        Assert.Single(outcomes.Where(x => !x));

        await using var verify = db.NewContext(companyA, tenantId: tenantId);
        var companies = await verify.Companies.OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(2, companies.Count);
        Assert.Single(companies.Where(x => x.ParentCompanyId.HasValue));
        Assert.Single(await verify.AuditLogs.IgnoreQueryFilters().Where(x => x.Module == "Group" &&
            x.Action == "Group.StructureChanged").ToListAsync());
        var parentById = companies.ToDictionary(x => x.Id, x => x.ParentCompanyId);
        foreach (var start in parentById.Keys)
        {
            var seen = new HashSet<Guid>();
            var current = start;
            while (parentById[current].HasValue)
            {
                Assert.True(seen.Add(current), "A circular group hierarchy was persisted.");
                current = parentById[current]!.Value;
            }
        }
    }

    [PostgresFact]
    public async Task Concurrent_exception_closures_allow_exactly_one_terminal_transition()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var exceptionId = Guid.NewGuid();
        var actorA = Guid.NewGuid();
        var actorB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Exception concurrency company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.ExceptionItems.Add(new ExceptionItem
            {
                Id = exceptionId, CompanyId = companyId,
                Category = ExceptionCategory.InterCompanyMirror,
                SourceType = "ConcurrencyAcceptance", SourceId = Guid.NewGuid(),
                Message = "Concurrent closure acceptance", Status = ExceptionStatus.Open,
                OwnerUserId = actorA, LastAttemptAt = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        async Task<bool> CloseAsync(Guid actor, ExceptionStatus outcome)
        {
            await using var context = db.NewContext(companyId, actor);
            var service = new ExceptionQueueService(context, new AuditService(context));
            try
            {
                await service.CloseAsync(companyId, exceptionId, actor, outcome,
                    $"Closed by concurrency actor {actor:N}");
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            CloseAsync(actorA, ExceptionStatus.Resolved),
            CloseAsync(actorB, ExceptionStatus.Dismissed));

        Assert.Single(outcomes.Where(x => x));
        Assert.Single(outcomes.Where(x => !x));

        await using var verify = db.NewContext(companyId);
        var item = await verify.ExceptionItems.SingleAsync(x => x.Id == exceptionId);
        Assert.Contains(item.Status, new[] { ExceptionStatus.Resolved, ExceptionStatus.Dismissed });
        Assert.NotNull(item.ResolvedAt);
        Assert.NotNull(item.ResolvedBy);
        Assert.False(string.IsNullOrWhiteSpace(item.ResolutionNote));
        var closureAudit = await verify.AuditLogs.Where(x =>
            x.CompanyId == companyId && x.EntityId == exceptionId &&
            (x.Action == "Exception.Resolved" || x.Action == "Exception.Dismissed")).ToListAsync();
        Assert.Single(closureAudit);
    }

    [PostgresFact]
    public async Task Concurrent_original_budget_submissions_create_only_one_version()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var actorA = Guid.NewGuid();
        var actorB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Budget concurrency MDA",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true,
                IsPublicSectorEntity = true
            });
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId, CompanyId = companyId, Code = "VOTE-CONCURRENCY",
                Name = "Concurrency Vote", Level = FundCentreLevel.Vote,
                FinancialYear = 2026, AppropriationAmount = 1000m
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = expenseAccountId, CompanyId = companyId, Code = "5100",
                Name = "Operating Expense", SubType = "EC-01",
                Type = GlAccountType.Expense, Currency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        async Task<bool> CreateOriginalAsync(Guid actor)
        {
            await using var context = db.NewContext(companyId, actor);
            var service = new PublicSectorService(context, new AuditService(context));
            try
            {
                await service.CreateBudgetVersionAsync(companyId, 2026,
                    PublicSectorBudgetVersionKind.Original, "USD", AccountingBasis.Accrual,
                    "Economic classification", "Concurrency MDA",
                    new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    "Appropriation Act 2026", null,
                    new[]
                    {
                        new PublicSectorService.BudgetVersionLineInput(
                            fundCentreId, expenseAccountId, null, "Operating Expense", "EC-01", 100m)
                    }, actor);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(CreateOriginalAsync(actorA), CreateOriginalAsync(actorB));

        Assert.Single(outcomes.Where(x => x));
        Assert.Single(outcomes.Where(x => !x));

        await using var verify = db.NewContext(companyId);
        var versions = await verify.PublicSectorBudgetVersions
            .Where(x => x.CompanyId == companyId && x.FinancialYear == 2026 &&
                x.Kind == PublicSectorBudgetVersionKind.Original)
            .Include(x => x.Lines)
            .ToListAsync();
        var version = Assert.Single(versions);
        Assert.Equal(1, version.VersionNumber);
        Assert.Single(version.Lines);
        Assert.Single(await verify.AuditLogs.Where(x =>
            x.CompanyId == companyId && x.EntityId == version.Id &&
            x.Action == "PublicSectorBudgetVersion.Created").ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_failures_for_the_same_source_refresh_one_open_exception_instead_of_duplicating_it()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var actorA = Guid.NewGuid();
        var actorB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Exception source-lock company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        async Task RaiseAsync(Guid actor, string message)
        {
            await using var context = db.NewContext(companyId, actor);
            await context.InTransactionAsync(async token =>
            {
                var service = new ExceptionQueueService(context, new AuditService(context));
                await service.RaiseAsync(companyId, ExceptionCategory.InterCompanyMirror,
                    "ConcurrentSource", sourceId, message, actor, token);
                await context.SaveChangesAsync(token);
            });
        }

        await Task.WhenAll(
            RaiseAsync(actorA, "First concurrent failure"),
            RaiseAsync(actorB, "Second concurrent failure"));

        await using var verify = db.NewContext(companyId);
        var items = await verify.ExceptionItems.Where(x =>
            x.CompanyId == companyId && x.SourceType == "ConcurrentSource" &&
            x.SourceId == sourceId && x.Status == ExceptionStatus.Open).ToListAsync();
        var item = Assert.Single(items);
        Assert.Equal(1, item.RetryCount);
        Assert.Contains(item.Message, new[] { "First concurrent failure", "Second concurrent failure" });
        var sourceAudit = await verify.AuditLogs.Where(x => x.CompanyId == companyId &&
            x.EntityId == item.Id && (x.Action == "Exception.Raised" ||
                x.Action == "Exception.RetryFailed")).ToListAsync();
        Assert.Equal(2, sourceAudit.Count);
    }
}
