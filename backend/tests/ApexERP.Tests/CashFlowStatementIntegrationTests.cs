using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashFlowStatementIntegrationTests
{
    [PostgresFact]
    public async Task Investing_cash_flow_uses_posted_cash_movement_and_discloses_non_cash_asset_acquisitions()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var ppeId = Guid.NewGuid();
        var ppePayableId = Guid.NewGuid();
        var equityId = Guid.NewGuid();
        var fxIncomeId = Guid.NewGuid();
        var impairmentExpenseId = Guid.NewGuid();
        var accumulatedDepreciationId = Guid.NewGuid();
        var operatingExpenseId = Guid.NewGuid();
        var financingExpenseId = Guid.NewGuid();
        var loanPayableId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Cash Flow Test Entity",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = companyId,
                Year = 2026,
                PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1),
                EndDate = new DateTime(2026, 3, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = ppeId, CompanyId = companyId, Code = "1600", Name = "Property, plant and equipment", Type = GlAccountType.Asset, CashFlowCategory = CashFlowCategory.Investing },
                new GlAccount { Id = ppePayableId, CompanyId = companyId, Code = "2105", Name = "Capital asset payable", Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.Investing },
                new GlAccount { Id = equityId, CompanyId = companyId, Code = "3000", Name = "Opening equity", Type = GlAccountType.Equity, CashFlowCategory = CashFlowCategory.Financing },
                new GlAccount { Id = fxIncomeId, CompanyId = companyId, Code = "4900", Name = "Unrealised FX gain", Type = GlAccountType.Income },
                new GlAccount { Id = impairmentExpenseId, CompanyId = companyId, Code = "6100", Name = "Impairment loss", Type = GlAccountType.Expense },
                new GlAccount { Id = accumulatedDepreciationId, CompanyId = companyId, Code = "1690", Name = "Accumulated depreciation", Type = GlAccountType.Asset },
                new GlAccount { Id = operatingExpenseId, CompanyId = companyId, Code = "6200", Name = "Operating supplier expense", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.Operating },
                new GlAccount { Id = financingExpenseId, CompanyId = companyId, Code = "6300", Name = "Financing interest expense", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.Financing },
                new GlAccount { Id = loanPayableId, CompanyId = companyId, Code = "2300", Name = "Loan payable", Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.Financing });
            seed.BankAccounts.Add(new BankAccount
            {
                CompanyId = companyId,
                Name = "Operating Bank",
                AccountNo = "TEST-001",
                BankName = "Test Bank",
                Currency = "USD",
                GlAccountId = cashId,
                CurrentBalance = 600m
            });

            var opening = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "OPEN-001",
                EntryDate = new DateTime(2026, 2, 28), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var paidAcquisition = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "INV-001",
                EntryDate = new DateTime(2026, 3, 10), Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = "ASSET-PURCHASE-PAID"
            };
            var creditAcquisition = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "INV-002",
                EntryDate = new DateTime(2026, 3, 18), Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = "ASSET-PURCHASE-CREDIT"
            };
            var fxRevaluation = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "FX-001",
                EntryDate = new DateTime(2026, 3, 25), Source = JournalSource.FxRevaluation, Status = JournalStatus.Posted,
                Reference = "CASH-FX-REVALUATION"
            };
            var impairment = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "IMP-001",
                EntryDate = new DateTime(2026, 3, 27), Source = JournalSource.Impairment, Status = JournalStatus.Posted,
                Reference = "NON-CASH-ASSET-IMPAIRMENT"
            };
            var mixedActivityPayment = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "MIXED-001",
                EntryDate = new DateTime(2026, 3, 28), Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = "INTEREST-AND-LOAN-PRINCIPAL"
            };
            seed.JournalEntries.AddRange(opening, paidAcquisition, creditAcquisition, fxRevaluation, impairment, mixedActivityPayment);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = opening.Id, GlAccountId = cashId, Debit = 1000m, BaseDebit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = opening.Id, GlAccountId = equityId, Credit = 1000m, BaseCredit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = paidAcquisition.Id, GlAccountId = ppeId, Debit = 400m, BaseDebit = 400m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = paidAcquisition.Id, GlAccountId = cashId, Credit = 400m, BaseCredit = 400m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = creditAcquisition.Id, GlAccountId = ppeId, Debit = 250m, BaseDebit = 250m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = creditAcquisition.Id, GlAccountId = ppePayableId, Credit = 250m, BaseCredit = 250m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = fxRevaluation.Id, GlAccountId = cashId, Debit = 50m, BaseDebit = 50m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = fxRevaluation.Id, GlAccountId = fxIncomeId, Credit = 50m, BaseCredit = 50m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = impairment.Id, GlAccountId = impairmentExpenseId, Debit = 35m, BaseDebit = 35m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = impairment.Id, GlAccountId = accumulatedDepreciationId, Credit = 35m, BaseCredit = 35m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mixedActivityPayment.Id, GlAccountId = operatingExpenseId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mixedActivityPayment.Id, GlAccountId = financingExpenseId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mixedActivityPayment.Id, GlAccountId = loanPayableId, Debit = 90m, BaseDebit = 90m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mixedActivityPayment.Id, GlAccountId = cashId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var companyContext = db.NewContext(companyId);
        var service = new CashFlowStatementService(companyContext, new ReportingService(companyContext));
        var result = await service.GetStatementAsync(companyId, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));

        Assert.Equal(-400m, result.NetCashFromInvesting);
        Assert.Equal(1000m, result.CashAtStart);
        Assert.Equal(550m, result.CashAtEnd);
        Assert.Equal(50m, result.FxEffectOnCash);
        Assert.Equal(-5m, result.NetCashFromOperating);
        Assert.Equal(-95m, Assert.Single(result.FinancingActivities).Amount);
        Assert.Contains(result.OperatingAdjustments,
            line => line.Label.Contains("Remove investing/financing", StringComparison.Ordinal) && line.Amount == 5m);
        Assert.Contains(result.OperatingAdjustments,
            line => line.Label.Contains("Impairment losses", StringComparison.Ordinal) && line.Amount == 35m);
        Assert.Equal(-450m, result.NetIncreaseInCash);
        Assert.Equal(0m, result.ReconciliationDifference);
        Assert.Empty(result.ClassificationExceptions);

        var missingRequiredIfrs18 = await service.GetStatementAsync(
            companyId, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31),
            ifrs18Presentation: null, requireIfrs18Profile: true);
        Assert.Contains(missingRequiredIfrs18.ClassificationExceptions,
            x => x.Contains("requires an effective IFRS 18 presentation", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("required; mapping incomplete", missingRequiredIfrs18.OperatingProfitStartingPointLabel,
            StringComparison.OrdinalIgnoreCase);

        var nonCash = Assert.Single(result.NonCashInvestingAndFinancing);
        Assert.Equal(250m, nonCash.Amount);
        Assert.Contains("ASSET-PURCHASE-CREDIT", nonCash.Label);
    }

    [Fact]
    public void Depreciation_addback_uses_only_exact_posted_source_journals_and_excludes_reversals()
    {
        var postedId = Guid.NewGuid();
        var reversedId = Guid.NewGuid();
        var wrongSourceId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var date = new DateTime(2026, 3, 31);
        var entries = new List<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)>
        {
            (120m, date, postedId),
            (80m, date, reversedId),
            (40m, date, wrongSourceId),
            (25m, date, missingId),
            (15m, date, null)
        };
        var journals = new Dictionary<Guid, CashFlowStatementService.DepreciationJournalEvidence>
        {
            [postedId] = new(date, JournalSource.Assets, JournalStatus.Posted, null, false),
            [reversedId] = new(date, JournalSource.Assets, JournalStatus.Reversed, date, true),
            [wrongSourceId] = new(date, JournalSource.Manual, JournalStatus.Posted, null, false)
        };

        var result = CashFlowStatementService.ResolveDepreciationAddBack(entries, journals, date, date);

        Assert.Equal(120m, result.Amount);
        Assert.Equal(3, result.UnsupportedCount);
    }

    [Fact]
    public void Depreciation_addback_rejects_journal_date_mismatch_and_unposted_sources()
    {
        var wrongDateId = Guid.NewGuid();
        var draftId = Guid.NewGuid();
        var date = new DateTime(2026, 3, 31);
        var entries = new List<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)>
        {
            (90m, date, wrongDateId),
            (60m, date, draftId)
        };
        var journals = new Dictionary<Guid, CashFlowStatementService.DepreciationJournalEvidence>
        {
            [wrongDateId] = new(date.AddDays(-1), JournalSource.Assets, JournalStatus.Posted, null, false),
            [draftId] = new(date, JournalSource.Assets, JournalStatus.Draft, null, false)
        };

        var result = CashFlowStatementService.ResolveDepreciationAddBack(entries, journals, date, date);

        Assert.Equal(0m, result.Amount);
        Assert.Equal(2, result.UnsupportedCount);
    }

    [Fact]
    public void Depreciation_reversal_after_reporting_period_preserves_historical_addback()
    {
        var sourceId = Guid.NewGuid();
        var date = new DateTime(2026, 3, 31);
        var reversalDate = new DateTime(2026, 4, 15);
        var entries = new List<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)>
        {
            (75m, date, sourceId)
        };
        var journals = new Dictionary<Guid, CashFlowStatementService.DepreciationJournalEvidence>
        {
            [sourceId] = new(date, JournalSource.Assets, JournalStatus.Reversed, reversalDate, true, true)
        };

        var historical = CashFlowStatementService.ResolveDepreciationAddBack(entries, journals, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
        var reversalPeriod = CashFlowStatementService.ResolveDepreciationAddBack(entries, journals, new DateTime(2026, 4, 1), new DateTime(2026, 4, 30));
        var combinedPeriod = CashFlowStatementService.ResolveDepreciationAddBack(entries, journals, new DateTime(2026, 3, 1), new DateTime(2026, 4, 30));

        Assert.Equal(75m, historical.Amount);
        Assert.Equal(0, historical.UnsupportedCount);
        Assert.Equal(-75m, reversalPeriod.Amount);
        Assert.Equal(0, reversalPeriod.UnsupportedCount);
        Assert.Equal(0m, combinedPeriod.Amount);
        Assert.Equal(0, combinedPeriod.UnsupportedCount);
    }

    [Fact]
    public void Depreciation_reversal_with_wrong_source_or_ambiguous_chain_is_not_recognised()
    {
        var sourceId = Guid.NewGuid();
        var date = new DateTime(2026, 3, 31);
        var entries = new List<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)>
        {
            (50m, date, sourceId)
        };
        var journals = new Dictionary<Guid, CashFlowStatementService.DepreciationJournalEvidence>
        {
            [sourceId] = new(date, JournalSource.Assets, JournalStatus.Reversed, date.AddDays(3), false)
        };

        var result = CashFlowStatementService.ResolveDepreciationAddBack(
            entries, journals, date, date.AddDays(5));

        Assert.Equal(0m, result.Amount);
        Assert.Equal(1, result.UnsupportedCount);
    }
    [PostgresFact]
    public async Task Cash_flow_requires_explicit_cash_equivalent_classification_for_bank_accounts()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Unclassified bank account entity",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.GlAccounts.Add(new GlAccount
            {
                CompanyId = companyId,
                Code = "1010",
                Name = "Unclassified demand deposit",
                Type = GlAccountType.Asset,
                IsBankAccount = true,
                CashFlowCategory = CashFlowCategory.NotApplicable
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new CashFlowStatementService(context, new ReportingService(context));
        var result = await service.GetStatementAsync(companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        Assert.Contains(result.ClassificationExceptions,
            exception => exception.Contains("not explicitly classified as cash and cash equivalents",
                StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0m, result.CashAtStart);
        Assert.Equal(0m, result.CashAtEnd);
    }

    [Fact]
    public void Depreciation_source_with_any_unverified_reversal_sibling_is_not_added_back()
    {
        var sourceId = Guid.NewGuid();
        var date = new DateTime(2026, 3, 31);
        var entries = new List<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)>
        {
            (85m, date, sourceId)
        };
        var journals = new Dictionary<Guid, CashFlowStatementService.DepreciationJournalEvidence>
        {
            // The original row still says Posted, but a Draft/Pending reversal sibling exists.
            [sourceId] = new(date, JournalSource.Assets, JournalStatus.Posted,
                date.AddDays(2), false, true)
        };

        var result = CashFlowStatementService.ResolveDepreciationAddBack(
            entries, journals, date, date.AddDays(5));

        Assert.Equal(0m, result.Amount);
        Assert.Equal(1, result.UnsupportedCount);
    }

}
