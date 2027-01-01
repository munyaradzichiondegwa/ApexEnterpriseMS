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
        var financingImpairmentExpenseId = Guid.NewGuid();
        var financingImpairmentOffsetId = Guid.NewGuid();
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
                new GlAccount { Id = financingImpairmentExpenseId, CompanyId = companyId, Code = "6110", Name = "Financing impairment loss", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.Financing },
                new GlAccount { Id = financingImpairmentOffsetId, CompanyId = companyId, Code = "2390", Name = "Financing impairment offset", Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.Financing },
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
            var financingImpairment = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "IMP-FIN-001",
                EntryDate = new DateTime(2026, 3, 29), Source = JournalSource.Impairment, Status = JournalStatus.Posted,
                Reference = "NON-CASH-FINANCING-IMPAIRMENT"
            };
            var mixedActivityPayment = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "MIXED-001",
                EntryDate = new DateTime(2026, 3, 28), Source = JournalSource.Manual, Status = JournalStatus.Posted,
                Reference = "INTEREST-AND-LOAN-PRINCIPAL"
            };
            seed.JournalEntries.AddRange(opening, paidAcquisition, creditAcquisition, fxRevaluation, impairment, financingImpairment, mixedActivityPayment);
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
                new JournalLine { JournalEntryId = financingImpairment.Id, GlAccountId = financingImpairmentExpenseId, Debit = 15m, BaseDebit = 15m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = financingImpairment.Id, GlAccountId = financingImpairmentOffsetId, Credit = 15m, BaseCredit = 15m, Currency = "USD", ExchangeRate = 1m },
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

        Assert.Equal(2, result.NonCashInvestingAndFinancing.Count);
        var nonCash = Assert.Single(result.NonCashInvestingAndFinancing,
            line => line.Label.Contains("ASSET-PURCHASE-CREDIT", StringComparison.Ordinal));
        Assert.Equal(250m, nonCash.Amount);
        var financingImpairmentDisclosure = Assert.Single(result.NonCashInvestingAndFinancing,
            line => line.Label.Contains("NON-CASH-FINANCING-IMPAIRMENT", StringComparison.Ordinal));
        Assert.Equal(15m, financingImpairmentDisclosure.Amount);
        Assert.Contains(result.OperatingAdjustments,
            line => line.Label.Contains("Remove investing/financing", StringComparison.Ordinal) && line.Amount == 20m);
    }

    [PostgresFact]
    public async Task US_GAAP_capitalised_interest_paid_from_a_dedicated_payable_account_is_investing_cash_flow()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var capitalisedInterestPayableId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "US GAAP Capitalised Interest Cash Flow Entity",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = cashId, CompanyId = companyId, Code = "1000", Name = "Bank",
                    Type = GlAccountType.Asset, IsBankAccount = true,
                    CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
                },
                new GlAccount
                {
                    Id = capitalisedInterestPayableId, CompanyId = companyId, Code = "2115",
                    Name = "Capitalised interest payable", Type = GlAccountType.Liability,
                    CashFlowCategory = CashFlowCategory.CapitalisedInterestPaid
                });
            var opening = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "OPEN-CAPINT",
                EntryDate = new DateTime(2026, 2, 28), Source = JournalSource.Manual,
                Status = JournalStatus.Posted
            };
            var payment = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "PAY-CAPINT",
                EntryDate = new DateTime(2026, 3, 15), Source = JournalSource.Manual,
                Status = JournalStatus.Posted, Reference = "CAPITALISED-INTEREST-PAID"
            };
            seed.JournalEntries.AddRange(opening, payment);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = opening.Id, GlAccountId = cashId,
                    Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m
                },
                new JournalLine
                {
                    JournalEntryId = opening.Id, GlAccountId = capitalisedInterestPayableId,
                    Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m
                },
                new JournalLine
                {
                    JournalEntryId = payment.Id, GlAccountId = capitalisedInterestPayableId,
                    Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m
                },
                new JournalLine
                {
                    JournalEntryId = payment.Id, GlAccountId = cashId,
                    Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new CashFlowStatementService(context, new ReportingService(context));
        var result = await service.GetStatementAsync(companyId,
            new DateTime(2026, 3, 1), new DateTime(2026, 3, 31),
            reportingFrameworkCode: "US_GAAP");

        Assert.Equal(-25m, result.NetCashFromInvesting);
        Assert.Equal(100m, result.CashAtStart);
        Assert.Equal(75m, result.CashAtEnd);
        Assert.Equal(0m, result.ReconciliationDifference);
        Assert.Empty(result.ClassificationExceptions);
    }

    [PostgresFact]
    public async Task Accrual_framework_cash_flow_requires_published_income_tax_cash_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "US GAAP tax disclosure evidence entity",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new CashFlowStatementService(context, new ReportingService(context));
        var result = await service.GetStatementAsync(companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31),
            reportingFrameworkCode: "US_GAAP", requireIncomeTaxCashFlowEvidence: true);

        Assert.False(result.IncomeTaxCashFlowEvidenceComplete);
        Assert.Contains(result.ClassificationExceptions,
            message => message.Contains("Framework accounting source-register access is not configured", StringComparison.Ordinal));

        var cashBasisResult = await service.GetStatementAsync(companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31),
            reportingFrameworkCode: "IPSAS_CASH");
        Assert.Contains(cashBasisResult.ClassificationExceptions,
            message => message.Contains("statement of cash receipts and payments", StringComparison.OrdinalIgnoreCase));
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
            [reversedId] = new(date, JournalSource.Assets, JournalStatus.Reversed, date, true, true),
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

    [Fact]
    public void Pre_IFRS18_IAS7_special_natures_fail_closed_without_an_approved_policy()
    {
        var accounts = new[]
        {
            new GlAccount { Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived },
            new GlAccount { Id = Guid.NewGuid(), Code = "3101", Type = GlAccountType.Equity, CashFlowCategory = CashFlowCategory.DividendsPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4102", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.DividendsReceived }
        };
        var result = Ias7CashFlowCategoryResolver.Resolve(accounts, new DateTime(2026, 1, 1), presentation: null);
        Assert.All(accounts, account => Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[account.Id]));
        Assert.Equal(4, result.Exceptions.Count);
        Assert.All(result.Exceptions, exception => Assert.Contains("approved, effective-dated IAS 7 cash-flow policy", exception, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Pre_IFRS18_IAS7_policy_applies_approved_choices_consistently_to_each_special_nature()
    {
        var accounts = new[]
        {
            new GlAccount { Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived },
            new GlAccount { Id = Guid.NewGuid(), Code = "3101", Type = GlAccountType.Equity, CashFlowCategory = CashFlowCategory.DividendsPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4102", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.DividendsReceived }
        };
        var policy = new Ias7CashFlowPolicyRecord(Guid.NewGuid(), "Operating", "Operating", "Investing", "Financing",
            new DateTime(2026, 1, 1), null, "Consistent policy supported by approved accounting analysis.",
            new[] { "IAS7-POLICY-APPROVAL-001" }, "Approved", Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow);
        var result = Ias7CashFlowCategoryResolver.Resolve(
            accounts, new DateTime(2026, 6, 30), presentation: null, ias7Policies: new[] { policy });
        Assert.Equal(CashFlowCategory.Operating, result.Categories[accounts[0].Id]);
        Assert.Equal(CashFlowCategory.Operating, result.Categories[accounts[1].Id]);
        Assert.Equal(CashFlowCategory.Financing, result.Categories[accounts[2].Id]);
        Assert.Equal(CashFlowCategory.Investing, result.Categories[accounts[3].Id]);
        Assert.Empty(result.Exceptions);
    }

    [Fact]
    public void US_GAAP_cash_flow_classification_is_fixed_and_ignores_conflicting_IAS7_policy()
    {
        var accounts = new[]
        {
            new GlAccount { Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived },
            new GlAccount { Id = Guid.NewGuid(), Code = "3101", Type = GlAccountType.Equity, CashFlowCategory = CashFlowCategory.DividendsPaid },
            new GlAccount { Id = Guid.NewGuid(), Code = "4102", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.DividendsReceived },
            new GlAccount { Id = Guid.NewGuid(), Code = "2115", Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.CapitalisedInterestPaid }
        };
        var conflictingIas7Policy = new Ias7CashFlowPolicyRecord(
            Guid.NewGuid(), "Financing", "Investing", "Investing", "Operating",
            new DateTime(2026, 1, 1), null, "Conflicting policy used to prove US GAAP does not inherit IAS 7 elections.",
            new[] { "US-GAAP-ASC230-REGRESSION-001" }, "Approved", Guid.NewGuid(), DateTime.UtcNow,
            Guid.NewGuid(), DateTime.UtcNow);

        var result = Ias7CashFlowCategoryResolver.Resolve(
            accounts, new DateTime(2026, 6, 30), presentation: null,
            ias7Policies: new[] { conflictingIas7Policy }, reportingFrameworkCode: "US_GAAP");

        Assert.Equal(CashFlowCategory.Operating, result.Categories[accounts[0].Id]);
        Assert.Equal(CashFlowCategory.Operating, result.Categories[accounts[1].Id]);
        Assert.Equal(CashFlowCategory.Financing, result.Categories[accounts[2].Id]);
        Assert.Equal(CashFlowCategory.Operating, result.Categories[accounts[3].Id]);
        Assert.Equal(CashFlowCategory.Investing, result.Categories[accounts[4].Id]);
        Assert.Empty(result.Exceptions);
    }

    [Fact]
    public void Capitalised_interest_cash_flow_fails_closed_outside_US_GAAP_until_framework_policy_is_supported()
    {
        var account = new GlAccount
        {
            Id = Guid.NewGuid(), Code = "2115", Type = GlAccountType.Liability,
            CashFlowCategory = CashFlowCategory.CapitalisedInterestPaid
        };
        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2026, 6, 30), presentation: null,
            reportingFrameworkCode: "IFRS");
        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[account.Id]);
        Assert.Contains(result.Exceptions, message =>
            message.Contains("cash-flow classification", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Special_cash_flow_natures_fail_closed_when_reporting_framework_is_unconfigured()
    {
        var account = new GlAccount
        {
            Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2026, 6, 30), presentation: null,
            reportingFrameworkCode: null);

        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[account.Id]);
        Assert.Contains(result.Exceptions, message =>
            message.Contains("explicitly selected reporting framework", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Pre_IFRS18_IAS7_policy_ignores_drafts_and_policies_outside_the_effective_date()
    {
        var account = new GlAccount { Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid };
        var draft = new Ias7CashFlowPolicyRecord(Guid.NewGuid(), "Operating", "Operating", "Investing", "Financing",
            new DateTime(2026, 1, 1), null, "Prepared policy awaits independent approval.",
            new[] { "IAS7-DRAFT-001" }, "Draft", Guid.NewGuid(), DateTime.UtcNow, null, null);
        var expired = draft with { Status = "Approved", ApprovedBy = Guid.NewGuid(), ApprovedAt = DateTime.UtcNow,
            EffectiveFrom = new DateTime(2025, 1, 1), EffectiveTo = new DateTime(2025, 12, 31) };
        var draftResult = Ias7CashFlowCategoryResolver.Resolve(new[] { account }, new DateTime(2026, 6, 30), null, ias7Policies: new[] { draft });
        var expiredResult = Ias7CashFlowCategoryResolver.Resolve(new[] { account }, new DateTime(2026, 6, 30), null, ias7Policies: new[] { expired });
        Assert.Equal(CashFlowCategory.NotApplicable, draftResult.Categories[account.Id]);
        Assert.Equal(CashFlowCategory.NotApplicable, expiredResult.Categories[account.Id]);
        Assert.NotEmpty(draftResult.Exceptions);
        Assert.NotEmpty(expiredResult.Exceptions);
    }

    [Fact]
    public void IFRS18_main_business_activity_uses_related_profit_or_loss_categories()
    {
        var interestPaid = new GlAccount { Id = Guid.NewGuid(), Code = "6101", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid };
        var interestReceived = new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived };
        var dividendsReceived = new GlAccount { Id = Guid.NewGuid(), Code = "4102", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.DividendsReceived };
        var profile = ApprovedIfrs18BusinessActivityProfile(investsInAssets: true);
        var presentation = CreateIfrs18CashFlowPresentation(profile,
            new Ifrs18AccountPresentationLine(interestPaid.Id, interestPaid.Code, "Interest expense", Ifrs18PresentationCategories.Operating, 10m),
            new Ifrs18AccountPresentationLine(interestReceived.Id, interestReceived.Code, "Interest income", Ifrs18PresentationCategories.Investing, 20m),
            new Ifrs18AccountPresentationLine(dividendsReceived.Id, dividendsReceived.Code, "Dividend income", Ifrs18PresentationCategories.Operating, 30m));

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { interestPaid, interestReceived, dividendsReceived },
            new DateTime(2027, 1, 1), presentation);

        Assert.Equal(CashFlowCategory.Operating, result.Categories[interestPaid.Id]);
        Assert.Equal(CashFlowCategory.Investing, result.Categories[interestReceived.Id]);
        Assert.Equal(CashFlowCategory.Operating, result.Categories[dividendsReceived.Id]);
        Assert.Empty(result.Exceptions);
    }

    [Fact]
    public void IFRS18_split_related_items_require_and_apply_one_consistent_IAS7_policy_choice()
    {
        var firstInterest = new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived };
        var secondInterest = new GlAccount { Id = Guid.NewGuid(), Code = "4102", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived };
        var profileWithoutChoice = ApprovedIfrs18BusinessActivityProfile(investsInAssets: true);
        var splitPresentation = CreateIfrs18CashFlowPresentation(profileWithoutChoice,
            new Ifrs18AccountPresentationLine(firstInterest.Id, firstInterest.Code, "Interest income A", Ifrs18PresentationCategories.Operating, 10m),
            new Ifrs18AccountPresentationLine(secondInterest.Id, secondInterest.Code, "Interest income B", Ifrs18PresentationCategories.Investing, 20m));

        var unresolved = Ias7CashFlowCategoryResolver.Resolve(
            new[] { firstInterest, secondInterest }, new DateTime(2027, 1, 1), splitPresentation);
        Assert.Equal(CashFlowCategory.NotApplicable, unresolved.Categories[firstInterest.Id]);
        Assert.Equal(CashFlowCategory.NotApplicable, unresolved.Categories[secondInterest.Id]);
        Assert.Contains(unresolved.Exceptions, x => x.Contains("cash-flow policy choice", StringComparison.OrdinalIgnoreCase));

        var profileWithChoice = ApprovedIfrs18BusinessActivityProfile(
            investsInAssets: true, interestReceivedCashFlowCategory: Ifrs18PresentationCategories.Investing);
        var approvedChoice = CreateIfrs18CashFlowPresentation(profileWithChoice,
            new Ifrs18AccountPresentationLine(firstInterest.Id, firstInterest.Code, "Interest income A", Ifrs18PresentationCategories.Operating, 10m),
            new Ifrs18AccountPresentationLine(secondInterest.Id, secondInterest.Code, "Interest income B", Ifrs18PresentationCategories.Investing, 20m));

        var resolved = Ias7CashFlowCategoryResolver.Resolve(
            new[] { firstInterest, secondInterest }, new DateTime(2027, 1, 1), approvedChoice);
        Assert.Equal(CashFlowCategory.Investing, resolved.Categories[firstInterest.Id]);
        Assert.Equal(CashFlowCategory.Investing, resolved.Categories[secondInterest.Id]);
        Assert.Empty(resolved.Exceptions);

        // A choice outside the related P&L categories must not be accepted.
        var invalidChoice = CreateIfrs18CashFlowPresentation(
            ApprovedIfrs18BusinessActivityProfile(investsInAssets: true,
                interestReceivedCashFlowCategory: Ifrs18PresentationCategories.Financing),
            new Ifrs18AccountPresentationLine(firstInterest.Id, firstInterest.Code, "Interest income A", Ifrs18PresentationCategories.Operating, 10m),
            new Ifrs18AccountPresentationLine(secondInterest.Id, secondInterest.Code, "Interest income B", Ifrs18PresentationCategories.Investing, 20m));
        var rejected = Ias7CashFlowCategoryResolver.Resolve(
            new[] { firstInterest, secondInterest }, new DateTime(2027, 1, 1), invalidChoice);
        Assert.Equal(CashFlowCategory.NotApplicable, rejected.Categories[firstInterest.Id]);
        Assert.Equal(CashFlowCategory.NotApplicable, rejected.Categories[secondInterest.Id]);
        Assert.Contains(rejected.Exceptions, x => x.Contains("within those associated categories", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void IFRS18_special_cash_flow_nature_fails_closed_without_an_approved_profile_or_related_mapping()
    {
        var interestReceived = new GlAccount { Id = Guid.NewGuid(), Code = "4101", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived };
        var noProfile = CreateIfrs18CashFlowPresentation(null);
        var noProfileResult = Ias7CashFlowCategoryResolver.Resolve(
            new[] { interestReceived }, new DateTime(2027, 1, 1), noProfile, requireIfrs18Profile: true);
        Assert.Equal(CashFlowCategory.NotApplicable, noProfileResult.Categories[interestReceived.Id]);
        Assert.Contains(noProfileResult.Exceptions, x => x.Contains("approved IFRS 18 main-business-activity profile", StringComparison.OrdinalIgnoreCase));

        var profile = ApprovedIfrs18BusinessActivityProfile(investsInAssets: true);
        var missingMapping = CreateIfrs18CashFlowPresentation(profile);
        var missingMappingResult = Ias7CashFlowCategoryResolver.Resolve(
            new[] { interestReceived }, new DateTime(2027, 1, 1), missingMapping);
        Assert.Equal(CashFlowCategory.NotApplicable, missingMappingResult.Categories[interestReceived.Id]);
        Assert.Contains(missingMappingResult.Exceptions, x => x.Contains("missing or ambiguous approved IFRS 18 profit-or-loss categories", StringComparison.OrdinalIgnoreCase));
    }

    private static Ifrs18BusinessActivityProfileRecord ApprovedIfrs18BusinessActivityProfile(
        bool investsInAssets,
        bool providesFinancing = false,
        string? interestPaidCashFlowCategory = null,
        string? interestReceivedCashFlowCategory = null,
        string? dividendsReceivedCashFlowCategory = null) =>
        new(Guid.NewGuid(), investsInAssets, providesFinancing,
            investsInAssets ? "The entity invests in assets as a main business activity." : string.Empty,
            investsInAssets ? new[] { "Approved investment activity evidence" } : Array.Empty<string>(),
            providesFinancing ? "The entity provides financing to customers as a main business activity." : string.Empty,
            providesFinancing ? new[] { "Approved financing activity evidence" } : Array.Empty<string>(),
            new DateTime(2027, 1, 1), null, "Approved", Guid.NewGuid(), DateTime.UtcNow,
            Guid.NewGuid(), DateTime.UtcNow, interestPaidCashFlowCategory,
            interestReceivedCashFlowCategory, dividendsReceivedCashFlowCategory);

    private static Ifrs18ProfitOrLossPresentation CreateIfrs18CashFlowPresentation(
        Ifrs18BusinessActivityProfileRecord? profile,
        params Ifrs18AccountPresentationLine[] accountLines) =>
        new(Guid.NewGuid(), new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), "USD",
            Array.Empty<Ifrs18PresentationLine>(), accountLines,
            0m, 0m, 0m, 0m, 0m, 0m, accountLines.Length, accountLines.Length,
            Array.Empty<Ifrs18AccountMapping>(), true, "Complete",
            profile, profile == null ? "No approved profile" : "Approved profile covers the period", "test-fingerprint");

    [PostgresFact]
    public async Task Cash_flow_statement_applies_approved_pre_IFRS18_IAS7_policy_classifications()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var priorPeriodId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var interestPaidId = Guid.NewGuid();
        var interestReceivedId = Guid.NewGuid();
        var dividendsPaidId = Guid.NewGuid();
        var dividendsReceivedId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "IAS 7 cash-flow classification entity",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod
                {
                    Id = priorPeriodId, CompanyId = companyId, Year = 2025, PeriodNo = 12,
                    StartDate = new DateTime(2025, 12, 1), EndDate = new DateTime(2025, 12, 31)
                },
                new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31)
                });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = interestPaidId, CompanyId = companyId, Code = "6101", Name = "Interest paid", Type = GlAccountType.Expense, CashFlowCategory = CashFlowCategory.InterestPaid },
                new GlAccount { Id = interestReceivedId, CompanyId = companyId, Code = "4101", Name = "Interest received", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.InterestReceived },
                new GlAccount { Id = dividendsPaidId, CompanyId = companyId, Code = "3101", Name = "Dividends paid", Type = GlAccountType.Equity, CashFlowCategory = CashFlowCategory.DividendsPaid },
                new GlAccount { Id = dividendsReceivedId, CompanyId = companyId, Code = "4102", Name = "Dividends received", Type = GlAccountType.Income, CashFlowCategory = CashFlowCategory.DividendsReceived });
            seed.BankAccounts.Add(new BankAccount
            {
                CompanyId = companyId, Name = "Operating Bank", AccountNo = "IAS7-001",
                BankName = "Test Bank", Currency = "USD", GlAccountId = cashId, CurrentBalance = 1010m
            });

            var opening = new JournalEntry
            {
                CompanyId = companyId, PeriodId = priorPeriodId, EntryNo = "OPEN-2026",
                EntryDate = new DateTime(2025, 12, 31), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var interestPaid = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "INT-P-001",
                EntryDate = new DateTime(2026, 1, 5), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var interestReceived = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "INT-R-001",
                EntryDate = new DateTime(2026, 1, 10), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var dividendsPaid = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "DIV-P-001",
                EntryDate = new DateTime(2026, 1, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var dividendsReceived = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "DIV-R-001",
                EntryDate = new DateTime(2026, 1, 20), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(opening, interestPaid, interestReceived, dividendsPaid, dividendsReceived);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = opening.Id, GlAccountId = cashId, Debit = 1000m, BaseDebit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = opening.Id, GlAccountId = dividendsPaidId, Credit = 1000m, BaseCredit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = interestPaid.Id, GlAccountId = interestPaidId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = interestPaid.Id, GlAccountId = cashId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = interestReceived.Id, GlAccountId = cashId, Debit = 15m, BaseDebit = 15m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = interestReceived.Id, GlAccountId = interestReceivedId, Credit = 15m, BaseCredit = 15m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = dividendsPaid.Id, GlAccountId = dividendsPaidId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = dividendsPaid.Id, GlAccountId = cashId, Credit = 20m, BaseCredit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = dividendsReceived.Id, GlAccountId = cashId, Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = dividendsReceived.Id, GlAccountId = dividendsReceivedId, Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new CashFlowStatementService(context, new ReportingService(context));
        var policy = new Ias7CashFlowPolicyRecord(Guid.NewGuid(), "Financing", "Investing", "Investing", "Financing",
            new DateTime(2026, 1, 1), null, "Consistent entity policy supported by accounting approval.",
            new[] { "IAS7-APPROVED-2026-001" }, "Approved", Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow);
        var result = await service.GetStatementAsync(companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), ias7Policies: new[] { policy });

        Assert.Equal(0m, result.NetCashFromOperating);
        Assert.Equal(40m, result.NetCashFromInvesting);
        Assert.Equal(-30m, result.NetCashFromFinancing);
        Assert.Equal(10m, result.NetIncreaseInCash);
        Assert.Equal(1000m, result.CashAtStart);
        Assert.Equal(1010m, result.CashAtEnd);
        Assert.Equal(0m, result.ReconciliationDifference);
        Assert.Empty(result.ClassificationExceptions);
    }

    [PostgresFact]
    public async Task Cash_flow_rejects_historical_cash_journal_with_a_draft_reversal_sibling()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var clearingId = Guid.NewGuid();
        var journalId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Cash Reversal Evidence Entity",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = cashId, CompanyId = companyId, Code = "1000", Name = "Bank",
                    Type = GlAccountType.Asset, IsBankAccount = true,
                    CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
                },
                new GlAccount
                {
                    Id = clearingId, CompanyId = companyId, Code = "2100", Name = "Clearing",
                    Type = GlAccountType.Liability, CashFlowCategory = CashFlowCategory.Operating
                });
            var original = new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId, EntryNo = "CASH-001",
                EntryDate = new DateTime(2026, 1, 15), Source = JournalSource.Manual,
                Reference = "CASH-001", Status = JournalStatus.Posted
            };
            var draftReversal = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "CASH-001-DRAFT-REV",
                EntryDate = new DateTime(2026, 1, 16), Source = JournalSource.Manual,
                Reference = "CASH-001", Status = JournalStatus.Draft, ReversalOfId = journalId
            };
            seed.JournalEntries.AddRange(original, draftReversal);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = journalId, GlAccountId = cashId,
                    Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m
                },
                new JournalLine
                {
                    JournalEntryId = journalId, GlAccountId = clearingId,
                    Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new CashFlowStatementService(context, new ReportingService(context));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetStatementAsync(companyId,
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 31)));

        Assert.Contains("blocked", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

}


public sealed class SupplierFinanceDisclosureIntegrationTests
{
    [PostgresFact]
    public async Task Notes_disclosure_blocks_an_arrangement_without_linked_AP_liability_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Supplier finance tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Supplier Finance Disclosure Entity",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.SupplierFinanceArrangements.Add(new SupplierFinanceArrangement
            {
                CompanyId = companyId, ArrangementReference = "SF-ARR-001",
                FinanceProviderName = "Example Finance Provider",
                TermsAndConditions = "Provider settles approved supplier invoices; entity pays provider on contractual maturity.",
                EffectiveFrom = new DateTime(2026, 1, 1), IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var service = new NotesToFinancialStatementsService(
            context, new ArService(context, gl), new ApService(context, gl));

        var notes = await service.GetNotesAsync(
            companyId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        var disclosure = Assert.Single(notes.SupplierFinanceArrangements);
        Assert.Equal("SF-ARR-001", disclosure.ArrangementReference);
        Assert.False(disclosure.IsComplete);
        Assert.Contains(disclosure.EvidenceExceptions,
            x => x.Contains("No AP liabilities are linked", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("incomplete", notes.SupplierFinanceDisclosureStatus, StringComparison.OrdinalIgnoreCase);
    }
}
