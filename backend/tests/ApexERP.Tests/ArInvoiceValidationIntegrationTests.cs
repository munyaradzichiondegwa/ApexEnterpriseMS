using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ArInvoiceValidationIntegrationTests
{
    private sealed record Fixture(Guid CompanyId, Guid CustomerId, Guid IncomeAccountId);

    private static async Task<Fixture> SeedAsync(TestDb db, bool customerActive = true)
    {
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        await using var ctx = db.NewContext(companyId);
        ctx.Companies.Add(new Company
        {
            Id = companyId, Name = "AR invoice validation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        ctx.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = companyId, Code = "AR-VALIDATION",
            Name = "AR Validation Customer", Currency = "USD",
            PaymentTermsDays = 30, IsActive = customerActive
        });
        ctx.GlAccounts.Add(new GlAccount
        {
            Id = incomeAccountId, CompanyId = companyId, Code = "4000",
            Name = "Sales income", Type = GlAccountType.Income, Currency = "USD",
            IsActive = true, IsPostable = true
        });
        await ctx.SaveChangesAsync();
        return new Fixture(companyId, customerId, incomeAccountId);
    }

    private static ArService CreateService(ApexErpDbContext ctx) =>
        new(ctx, new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));

    private static ArInvoiceLineRequest ValidLine(Guid incomeAccountId) =>
        new("Consulting services", 1m, 100m, null, incomeAccountId);

    [PostgresFact]
    public async Task AR_invoice_creation_rejects_inactive_customer_and_invalid_denominations()
    {
        await using var db = await TestDb.CreateAsync();
        var inactive = await SeedAsync(db, customerActive: false);
        await using (var ctx = db.NewContext(inactive.CompanyId))
        {
            var service = CreateService(ctx);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(inactive.CompanyId, inactive.CustomerId,
                    new DateTime(2026, 12, 10), "USD", 1m,
                    new[] { ValidLine(inactive.IncomeAccountId) }, Guid.NewGuid()));
            Assert.Contains("inactive customer", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await ctx.ArInvoices.ToListAsync());
        }

        var active = await SeedAsync(db);
        await using (var ctx = db.NewContext(active.CompanyId))
        {
            var service = CreateService(ctx);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(active.CompanyId, active.CustomerId,
                    new DateTime(2026, 12, 10), "US", 1m,
                    new[] { ValidLine(active.IncomeAccountId) }, Guid.NewGuid()));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(active.CompanyId, active.CustomerId,
                    new DateTime(2026, 12, 10), "USD", 0m,
                    new[] { ValidLine(active.IncomeAccountId) }, Guid.NewGuid()));
            Assert.Empty(await ctx.ArInvoices.ToListAsync());
        }
    }

    [PostgresFact]
    public async Task AR_invoice_creation_rejects_empty_and_non_positive_invoice_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                Array.Empty<ArInvoiceLineRequest>(), Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { new ArInvoiceLineRequest("Invalid quantity", 0m, 100m, null, f.IncomeAccountId) },
                Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { new ArInvoiceLineRequest("Invalid price", 1m, -1m, null, f.IncomeAccountId) },
                Guid.NewGuid()));
        Assert.Empty(await ctx.ArInvoices.ToListAsync());
    }
    [PostgresFact]
    public async Task AR_invoice_creation_rejects_foreign_or_non_income_ledger_dimensions()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { ValidLine(Guid.NewGuid()) }, Guid.NewGuid()));
        Assert.Empty(await ctx.ArInvoices.ToListAsync());
    }

}
