using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class CrmSalesQuoteDatabaseIntegrityTests
{
    [PostgresFact]
    public async Task Quote_versions_are_append_only_and_existing_snapshots_cannot_be_changed_or_deleted()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        const string versionOne = """{"Version":1,"CreatedAtUtc":"2026-12-24T00:00:00Z","ValidUntil":"2026-12-31T00:00:00Z","Notes":"Original terms","Lines":[]}""";
        const string versionTwo = """{"Version":2,"CreatedAtUtc":"2026-12-24T01:00:00Z","ValidUntil":"2027-01-31T00:00:00Z","Notes":"Revised terms","Lines":[]}""";

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Quote integrity tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Quote integrity company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "QUOTE-INTEGRITY",
                Name = "Quote integrity customer", Currency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using (var create = db.NewContext(companyId, actorId, tenantId))
        {
            create.SalesQuotes.Add(new SalesQuote
            {
                Id = quoteId, CompanyId = companyId, CustomerId = customerId,
                QuoteNo = "QT-INTEGRITY-001",
                QuoteDate = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
                ValidUntil = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                CurrentVersion = 1, Status = "Draft", VersionsJson = "[" + versionOne + "]",
                CreatedBy = actorId
            });
            await create.SaveChangesAsync();
        }

        await using (var append = db.NewContext(companyId, actorId, tenantId))
        {
            var quote = await append.SalesQuotes.SingleAsync(x => x.Id == quoteId);
            quote.CurrentVersion = 2;
            quote.ValidUntil = new DateTime(2027, 1, 31, 0, 0, 0, DateTimeKind.Utc);
            quote.VersionsJson = "[" + versionOne + "," + versionTwo + "]";
            await append.SaveChangesAsync();
        }

        await using (var tamper = db.NewContext(companyId, actorId, tenantId))
        {
            var quote = await tamper.SalesQuotes.SingleAsync(x => x.Id == quoteId);
            quote.VersionsJson = "[" + versionOne.Replace("Original terms", "Tampered terms") + "," + versionTwo + "]";
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => tamper.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.RaiseException, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }

        await using (var delete = db.NewContext(companyId, actorId, tenantId))
        {
            var quote = await delete.SalesQuotes.SingleAsync(x => x.Id == quoteId);
            delete.SalesQuotes.Remove(quote);
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => delete.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.RaiseException, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var persisted = await verify.SalesQuotes.SingleAsync(x => x.Id == quoteId);
        Assert.Equal(2, persisted.CurrentVersion);
        Assert.Contains("Original terms", persisted.VersionsJson);
        Assert.Contains("Revised terms", persisted.VersionsJson);
    }

    [PostgresFact]
    public async Task Quote_database_constraints_reject_self_approval_and_invalid_lifecycle_states()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Quote constraints tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Quote constraints company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "QUOTE-CONSTRAINTS",
                Name = "Quote constraints customer", Currency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, actorId, tenantId);
        var quote = new SalesQuote
        {
            CompanyId = companyId, CustomerId = customerId, CreatedBy = actorId,
            QuoteNo = "QT-CONSTRAINT-001",
            QuoteDate = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc),
            ValidUntil = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            CurrentVersion = 1, Status = "Draft",
            VersionsJson = """[{"Version":1,"CreatedAtUtc":"2026-12-24T00:00:00Z","ValidUntil":"2026-12-31T00:00:00Z","Notes":null,"Lines":[]}]"""
        };
        context.SalesQuotes.Add(quote);
        await context.SaveChangesAsync();

        quote.Status = "Approved";
        quote.SubmittedAt = DateTime.UtcNow;
        quote.ApprovedBy = actorId;
        quote.ApprovedAt = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, pg.SqlState);
        Assert.Equal("CK_SalesQuotes_IndependentApproval", pg.ConstraintName);
    }
}
