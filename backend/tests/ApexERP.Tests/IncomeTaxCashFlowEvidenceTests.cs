using System.Text.Json;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class IncomeTaxCashFlowEvidenceTests
{
    private sealed record Seed(Guid CompanyId, Guid TenantId, Guid PeriodId, Guid JournalId,
        Guid TaxAccountId, Guid CashAccountId, Guid TaxLineId);

    private static async Task<Seed> SeedAsync(TestDb db, CashFlowCategory cashCategory)
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var taxAccountId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var taxLineId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Income tax evidence tenant" });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Income tax evidence company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
            StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 6, 30),
            Status = PeriodStatus.Open
        });
        seed.GlAccounts.AddRange(
            new GlAccount
            {
                Id = taxAccountId, CompanyId = companyId, Code = "2200",
                Name = "Current income tax payable", Type = GlAccountType.Liability,
                Currency = "USD", IsActive = true, IsPostable = true
            },
            new GlAccount
            {
                Id = cashAccountId, CompanyId = companyId, Code = "1000",
                Name = "Operating bank", Type = GlAccountType.Asset,
                Currency = "USD", IsActive = true, IsPostable = true,
                IsBankAccount = true, CashFlowCategory = cashCategory
            });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = journalId, CompanyId = companyId, PeriodId = periodId,
            EntryNo = "TAX-CASH-001", EntryDate = new DateTime(2026, 6, 15),
            Source = JournalSource.Manual, Status = JournalStatus.Posted
        });
        seed.JournalLines.AddRange(
            new JournalLine
            {
                Id = taxLineId, JournalEntryId = journalId, GlAccountId = taxAccountId,
                Debit = 100m, Credit = 0m, BaseDebit = 100m, BaseCredit = 0m,
                Currency = "USD", ExchangeRate = 1m
            },
            new JournalLine
            {
                JournalEntryId = journalId, GlAccountId = cashAccountId,
                Debit = 0m, Credit = 100m, BaseDebit = 0m, BaseCredit = 100m,
                Currency = "USD", ExchangeRate = 1m
            });
        await seed.SaveChangesAsync();
        return new Seed(companyId, tenantId, periodId, journalId, taxAccountId, cashAccountId, taxLineId);
    }

    private static (JsonElement Payload, SourceScheduleBasis Basis) TaxSchedule(
        Seed seed, CashFlowCategory? activityCategory = null)
    {
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "USD",
            new[] { "tax-return-2026-06", "bank-confirmation-2026-06" },
            "Current tax payable and cash movement reconciliation")
        {
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Current tax paid",
                    new[] { seed.TaxAccountId }, true, -1)
                {
                    JournalLineIds = new[] { seed.TaxLineId },
                    CashFlowActivityCategory = activityCategory
                }
            }
        };
        var input = new TaxScheduleInput(basis, 400m, 0m, 0m, 0m, 0m, 0m,
            25m, 0m, new CurrentTaxRollForward(100m, 100m, 0m, 100m, 25m, 75m),
            Array.Empty<TaxTemporaryDifference>())
        {
            CurrentTaxReceivable = new CurrentTaxReceivableRollForward(25m, 0m, 0m, 25m, 0m)
        };
        return (JsonSerializer.SerializeToElement(input,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)), basis);
    }

    [Theory]
    [InlineData("US_GAAP", "US_GAAP", true)]
    [InlineData("US_GAAP", "IFRS", false)]
    [InlineData("IFRS", "IFRS", true)]
    [InlineData("IPSAS_ACCRUAL", "IPSAS_CASH", false)]
    [InlineData(null, "IFRS", true)]
    public void Published_income_tax_register_must_match_selected_reporting_framework(
        string? selectedFramework, string registerFramework, bool expected)
    {
        Assert.Equal(expected,
            GroupFinancialStatementPackService.IsIncomeTaxRegisterFrameworkMatch(
                selectedFramework, registerFramework));
    }

    [PostgresFact]
    public async Task Published_income_tax_cash_movements_require_exact_cash_equivalent_counterpart_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db, CashFlowCategory.CashAndCashEquivalents);
        await using var context = db.NewContext(seed.CompanyId, tenantId: seed.TenantId);
        var (payload, basis) = TaxSchedule(seed);

        var movements = await GroupFinancialStatementPackService.ResolveIncomeTaxCashFlowMovementsAsync(
            context, seed.CompanyId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30),
            payload, basis, CancellationToken.None);
        var movement = Assert.Single(movements);
        Assert.Equal(seed.TaxAccountId, movement.TaxControlAccountId);
        Assert.Equal(seed.CashAccountId, movement.CashAccountId);
        Assert.Equal(-100m, movement.CashMovement);
        Assert.Equal(CashFlowCategory.Operating, movement.ActivityCategory);
        Assert.Equal("Current tax paid", movement.Caption);
    }

    [PostgresFact]
    public async Task Income_tax_cash_flows_use_an_explicit_investing_or_financing_category_when_identifiable()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db, CashFlowCategory.CashAndCashEquivalents);
        await using var context = db.NewContext(seed.CompanyId, tenantId: seed.TenantId);
        var (payload, basis) = TaxSchedule(seed, CashFlowCategory.Investing);

        var movement = Assert.Single(await GroupFinancialStatementPackService.ResolveIncomeTaxCashFlowMovementsAsync(
            context, seed.CompanyId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30),
            payload, basis, CancellationToken.None));
        Assert.Equal(CashFlowCategory.Investing, movement.ActivityCategory);

        var (invalidPayload, invalidBasis) = TaxSchedule(seed, CashFlowCategory.CashAndCashEquivalents);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GroupFinancialStatementPackService.ResolveIncomeTaxCashFlowMovementsAsync(
                context, seed.CompanyId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30),
                invalidPayload, invalidBasis, CancellationToken.None));
        Assert.Contains("operating, investing or financing", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Same_period_tax_journal_reversal_requires_exact_cash_counterparts_on_both_sides()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db, CashFlowCategory.CashAndCashEquivalents);
        await using (var context = db.NewContext(seed.CompanyId, tenantId: seed.TenantId))
        {
            var original = await context.JournalEntries.SingleAsync(x => x.Id == seed.JournalId);
            original.Status = JournalStatus.Reversed;
            context.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = seed.CompanyId, PeriodId = seed.PeriodId,
                EntryNo = "TAX-CASH-REV-001", EntryDate = new DateTime(2026, 6, 20),
                Source = JournalSource.Manual, Status = JournalStatus.Posted,
                ReversalOfId = seed.JournalId,
                Lines = new List<JournalLine>
                {
                    new()
                    {
                        GlAccountId = seed.TaxAccountId, Debit = 0m, Credit = 100m,
                        BaseDebit = 0m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m
                    },
                    new()
                    {
                        GlAccountId = seed.CashAccountId, Debit = 100m, Credit = 0m,
                        BaseDebit = 100m, BaseCredit = 0m, Currency = "USD", ExchangeRate = 1m
                    }
                }
            });
            await context.SaveChangesAsync();
        }

        await using var verification = db.NewContext(seed.CompanyId, tenantId: seed.TenantId);
        var (payload, basis) = TaxSchedule(seed);
        await GroupFinancialStatementPackService.RequireIncomeTaxCashCounterpartEvidenceAsync(
            verification, seed.CompanyId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30),
            payload, basis, CancellationToken.None);
    }

    [PostgresFact]
    public async Task Income_tax_cash_movement_rejects_bank_account_without_cash_equivalent_classification()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db, CashFlowCategory.Operating);
        await using var context = db.NewContext(seed.CompanyId, tenantId: seed.TenantId);
        var (payload, basis) = TaxSchedule(seed);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            GroupFinancialStatementPackService.RequireIncomeTaxCashCounterpartEvidenceAsync(
                context, seed.CompanyId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30),
                payload, basis, CancellationToken.None));
        Assert.Contains("cash-equivalent GL line", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
