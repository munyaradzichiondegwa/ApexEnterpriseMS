using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class PayrollWorkflowValidationTests
{
    [PostgresFact]
    public async Task Payroll_rejects_an_invalid_period_before_creating_a_run()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using var ctx = db.NewContext(companyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(companyId, 13, 2026, currency: "USD"));

        Assert.Contains("valid payroll month and year", error.Message);
        Assert.Empty(await ctx.PayrollRuns.ToListAsync());
    }

    [PostgresFact]
    public async Task Payroll_rejects_negative_employee_allowances_before_creating_a_run()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using var ctx = db.NewContext(companyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(companyId, 12, 2026,
                new Dictionary<Guid, decimal> { [Guid.NewGuid()] = -1m }, "USD"));

        Assert.Contains("allowances cannot be negative", error.Message);
        Assert.Empty(await ctx.PayrollRuns.ToListAsync());
    }

    [Fact]
    public void Payroll_fails_closed_when_currency_specific_statutory_rates_are_missing()
    {
        var service = new PayrollService(null!, null!);

        var error = Assert.Throws<InvalidOperationException>(() =>
            service.CalculateNssaEmployee(1000m, null, "USD"));

        Assert.Contains("No approved NSSA employee rate", error.Message);
    }

    [Fact]
    public async Task CRM_rejects_a_sales_order_without_valid_lines_before_database_access()
    {
        var service = new CrmService(null!, null!);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateSalesOrderAsync(Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 12, 1),
                Array.Empty<SalesOrderLineRequest>()));
        Assert.Contains("at least one valid item line", error.Message);
    }

    [Fact]
    public async Task Grants_reject_a_non_positive_award_before_database_access()
    {
        var service = new GrantService(null!, null!, null!);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateGrantAsync(Guid.NewGuid(), "G-TEST", "Test grant", Guid.NewGuid(),
                0m, "USD", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
                10m, "{}", true));
        Assert.Contains("positive award amount", error.Message);
    }

    private static PayrollService CreateService(ApexErpDbContext ctx)
    {
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        return new PayrollService(ctx, gl);
    }
}
