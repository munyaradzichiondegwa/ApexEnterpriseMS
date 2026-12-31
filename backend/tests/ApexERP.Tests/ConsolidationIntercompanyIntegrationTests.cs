using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ConsolidationIntercompanyIntegrationTests
{
    private sealed record SeededGroup(
        Guid TenantId, Guid ParentId, Guid CompanyAId, Guid CompanyBId,
        Guid IntercompanyAccountId);

    private static async Task<SeededGroup> SeedGroupAsync(TestDb db, decimal payableAmount,
        string buyerCurrency = "USD", decimal? buyerToGroupRate = null, bool addMatchedTransaction = false)
    {
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var intercompanyAccountId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var payableAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var parentPeriodId = Guid.NewGuid();
        var periodAId = Guid.NewGuid();
        var periodBId = Guid.NewGuid();

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Intercompany consolidation tenant", IsActive = true
        });
        seed.Companies.AddRange(
            new Company
            {
                Id = parentId, TenantId = tenantId, Name = "Intercompany Parent",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            },
            new Company
            {
                Id = companyAId, TenantId = tenantId, Name = "Intercompany Seller",
                BaseCurrency = "USD", FunctionalCurrency = "USD",
                ParentCompanyId = parentId, OwnershipPercentage = 100m, IsActive = true
            },
            new Company
            {
                Id = companyBId, TenantId = tenantId, Name = "Intercompany Buyer",
                BaseCurrency = buyerCurrency, FunctionalCurrency = buyerCurrency,
                ParentCompanyId = parentId, OwnershipPercentage = 100m, IsActive = true
            });
        seed.GlAccounts.AddRange(
            new GlAccount
            {
                CompanyId = parentId, Code = "BANK-GROUP", Name = "Group cash",
                Type = GlAccountType.Asset, Currency = "USD", IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            },
            new GlAccount
            {
                CompanyId = companyAId, Code = "BANK-SELLER", Name = "Seller cash",
                Type = GlAccountType.Asset, Currency = "USD", IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            },
            new GlAccount
            {
                CompanyId = companyBId, Code = "BANK-BUYER", Name = "Buyer cash",
                Type = GlAccountType.Asset, Currency = buyerCurrency, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            },
            new GlAccount
            {
                Id = intercompanyAccountId, CompanyId = companyAId, Code = "IC-100",
                Name = "Due from group company", Type = GlAccountType.Asset, Currency = "USD",
                IsIntercompanyAccount = true, IntercompanyCounterpartyCompanyId = companyBId, CashFlowCategory = CashFlowCategory.Operating
            },
            new GlAccount
            {
                Id = revenueAccountId, CompanyId = companyAId, Code = "4000",
                Name = "Intercompany revenue", Type = GlAccountType.Income, Currency = "USD"
            },
            new GlAccount
            {
                Id = payableAccountId, CompanyId = companyBId, Code = "IC-100",
                Name = "Due to group company", Type = GlAccountType.Liability, Currency = buyerCurrency,
                IsIntercompanyAccount = true, IntercompanyCounterpartyCompanyId = companyAId, CashFlowCategory = CashFlowCategory.Operating
            },
            new GlAccount
            {
                Id = expenseAccountId, CompanyId = companyBId, Code = "5000",
                Name = "Intercompany expense", Type = GlAccountType.Expense, Currency = buyerCurrency
            });
        seed.AccountingPeriods.AddRange(
            new AccountingPeriod
            {
                Id = parentPeriodId, CompanyId = parentId, Year = 2026, PeriodNo = 1,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                Status = PeriodStatus.Closed
            },
            new AccountingPeriod
            {
                Id = periodAId, CompanyId = companyAId, Year = 2026, PeriodNo = 1,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                Status = PeriodStatus.Closed
            },
            new AccountingPeriod
            {
                Id = periodBId, CompanyId = companyBId, Year = 2026, PeriodNo = 1,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                Status = PeriodStatus.Closed
            });

        var sellerJournal = new JournalEntry
        {
            CompanyId = companyAId, EntryNo = "JE-IC-SELL",
            Description = "Intercompany sale", EntryDate = new DateTime(2026, 1, 15),
            PeriodId = periodAId, Source = JournalSource.Manual, Status = JournalStatus.Posted
        };
        var buyerJournal = new JournalEntry
        {
            CompanyId = companyBId, EntryNo = "JE-IC-BUY",
            Description = "Intercompany purchase", EntryDate = new DateTime(2026, 1, 15),
            PeriodId = periodBId, Source = JournalSource.Manual, Status = JournalStatus.Posted
        };
        seed.JournalEntries.AddRange(sellerJournal, buyerJournal);
        seed.JournalLines.AddRange(
            new JournalLine
            {
                JournalEntryId = sellerJournal.Id, GlAccountId = intercompanyAccountId,
                Debit = 100m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 100m, BaseCredit = 0m
            },
            new JournalLine
            {
                JournalEntryId = sellerJournal.Id, GlAccountId = revenueAccountId,
                Debit = 0m, Credit = 100m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 0m, BaseCredit = 100m
            },
            new JournalLine
            {
                JournalEntryId = buyerJournal.Id, GlAccountId = expenseAccountId,
                Debit = payableAmount, Credit = 0m, Currency = buyerCurrency, ExchangeRate = 1m,
                BaseDebit = payableAmount, BaseCredit = 0m
            },
            new JournalLine
            {
                JournalEntryId = buyerJournal.Id, GlAccountId = payableAccountId,
                Debit = 0m, Credit = payableAmount, Currency = buyerCurrency, ExchangeRate = 1m,
                BaseDebit = 0m, BaseCredit = payableAmount
            });
        if (buyerToGroupRate.HasValue)
        {
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyBId, FromCurrency = buyerCurrency, ToCurrency = "USD",
                RateDate = new DateTime(2026, 1, 1), Rate = buyerToGroupRate.Value,
                RateSource = "Test treasury rate", SourceReference = "TEST/IC/2026-01-01",
                ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
            });
        }
        if (addMatchedTransaction)
        {
            seed.IntercompanyTransactions.Add(new IntercompanyTransaction
            {
                CompanyId = companyAId, FromCompanyId = companyAId, ToCompanyId = companyBId,
                TransactionDate = new DateTime(2026, 1, 15),
                Description = "Linked source and mirror journals",
                Amount = payableAmount, Currency = buyerCurrency,
                Status = IntercompanyStatus.Matched,
                SourceJournalEntryId = sellerJournal.Id,
                MirrorJournalEntryId = buyerJournal.Id
            });
        }
        await seed.SaveChangesAsync();
        return new SeededGroup(tenantId, parentId, companyAId, companyBId, intercompanyAccountId);
    }

    [PostgresFact]
    public async Task Consolidation_fails_closed_on_a_reversal_pointer_without_a_reversed_source()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        await using (var seed = db.NewContext(group.ParentId, tenantId: group.TenantId))
        {
            var original = await seed.JournalEntries.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyAId && x.EntryNo == "JE-IC-SELL");
            seed.JournalEntries.Add(new JournalEntry
            {
                CompanyId = group.CompanyAId, EntryNo = "JE-IC-SELL-BAD-REVERSAL",
                Description = "Malformed reversal pointer", EntryDate = new DateTime(2026, 1, 16),
                PeriodId = original.PeriodId, Source = original.Source, Reference = original.Reference,
                Status = JournalStatus.Posted, ReversalOfId = original.Id
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(context, new ReportingService(context), new GroupScopeService(context));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31)));
        Assert.Contains("journal reversal", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Intercompany_netting_uses_the_payers_supplier_ap_and_payeers_sender_ar_controls_atomically()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var periodAId = Guid.NewGuid();
        var periodBId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var arAId = Guid.NewGuid();
        var apBId = Guid.NewGuid();
        var revenueAId = Guid.NewGuid();
        var expenseBId = Guid.NewGuid();
        var bankAId = Guid.NewGuid();
        var bankBId = Guid.NewGuid();
        var sourceJournalId = Guid.NewGuid();
        var mirrorJournalId = Guid.NewGuid();
        var sourceInvoiceId = Guid.NewGuid();
        var mirrorInvoiceId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Intercompany netting tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyAId, TenantId = tenantId, Name = "Intercompany seller", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyBId, TenantId = tenantId, Name = "Intercompany buyer", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = periodAId, CompanyId = companyAId, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31), Status = PeriodStatus.Open },
                new AccountingPeriod { Id = periodBId, CompanyId = companyBId, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arAId, CompanyId = companyAId, Code = "AR-IC", Name = "Intercompany AR", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = apBId, CompanyId = companyBId, Code = "AP-IC", Name = "Intercompany AP", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = revenueAId, CompanyId = companyAId, Code = "REV-IC", Name = "Intercompany revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseBId, CompanyId = companyBId, Code = "EXP-IC", Name = "Intercompany expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAId, CompanyId = companyAId, Code = "BANK-IC-A", Name = "Seller bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = bankBId, CompanyId = companyBId, Code = "BANK-IC-B", Name = "Buyer bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyAId, Code = "IC-BUYER", Name = "Group buyer", Currency = "USD", LinkedCompanyId = companyBId, IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyBId, Code = "IC-SELLER", Name = "Group seller", Currency = "USD", LinkedCompanyId = companyAId, ApAccountId = apBId, IsActive = true });
            seed.InterCompanyRules.AddRange(
                new InterCompanyRule { CompanyId = companyAId, FromCompanyId = companyAId, ToCompanyId = companyBId, DefaultSenderArAccountId = arAId, DefaultReceiverApAccountId = expenseBId, IsActive = true },
                new InterCompanyRule { CompanyId = companyBId, FromCompanyId = companyBId, ToCompanyId = companyAId, DefaultSenderArAccountId = Guid.NewGuid(), DefaultReceiverApAccountId = Guid.NewGuid(), IsActive = true });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = sourceJournalId, CompanyId = companyAId, EntryNo = "IC-SOURCE-01", EntryDate = new DateTime(2026, 3, 15), PeriodId = periodAId, Source = JournalSource.AR, Status = JournalStatus.Posted },
                new JournalEntry { Id = mirrorJournalId, CompanyId = companyBId, EntryNo = "IC-MIRROR-01", EntryDate = new DateTime(2026, 3, 15), PeriodId = periodBId, Source = JournalSource.AP, Status = JournalStatus.Posted });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = sourceJournalId, GlAccountId = arAId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = sourceJournalId, GlAccountId = revenueAId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mirrorJournalId, GlAccountId = expenseBId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = mirrorJournalId, GlAccountId = apBId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m });
            seed.ArInvoices.Add(new ArInvoice
            {
                Id = sourceInvoiceId, CompanyId = companyAId, CustomerId = customerId, InvoiceNo = "AR-IC-001",
                InvoiceDate = new DateTime(2026, 3, 15), DueDate = new DateTime(2026, 3, 31), Currency = "USD",
                ExchangeRate = 1m, Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
                JournalEntryId = sourceJournalId
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = mirrorInvoiceId, CompanyId = companyBId, SupplierId = supplierId, InvoiceNo = "AP-IC-001",
                InvoiceDate = new DateTime(2026, 3, 15), DueDate = new DateTime(2026, 3, 31), Currency = "USD",
                ExchangeRate = 1m, Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
                JournalEntryId = mirrorJournalId, IsIntercompanyMirror = true
            });
            seed.IntercompanyTransactions.Add(new IntercompanyTransaction
            {
                Id = transactionId, CompanyId = companyAId, FromCompanyId = companyAId, ToCompanyId = companyBId,
                TransactionDate = new DateTime(2026, 3, 15), Amount = 100m, Currency = "USD",
                Status = IntercompanyStatus.Matched, SourceArInvoiceId = sourceInvoiceId,
                SourceJournalEntryId = sourceJournalId, MirrorApInvoiceId = mirrorInvoiceId,
                MirrorJournalEntryId = mirrorJournalId
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyAId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var intercompany = new InterCompanyService(context, gl, null!);
        var batch = await intercompany.ExecuteNettingAsync(companyAId, companyBId, new DateTime(2026, 3, 31), bankAId, bankBId);

        Assert.Equal(companyBId, batch.PayerCompanyId);
        Assert.Equal(100m, batch.NetAmount);
        Assert.NotEqual(batch.SettlementJournalEntryIdPayer, batch.SettlementJournalEntryIdPayee);
        var settled = await context.IntercompanyTransactions.IgnoreQueryFilters().SingleAsync(x => x.Id == transactionId);
        Assert.Equal(IntercompanyStatus.Settled, settled.Status);
        Assert.Equal(batch.Id, settled.NettingBatchId);
        var payerJournal = await context.JournalEntries.IgnoreQueryFilters().Include(x => x.Lines)
            .SingleAsync(x => x.Id == batch.SettlementJournalEntryIdPayer);
        var payeeJournal = await context.JournalEntries.IgnoreQueryFilters().Include(x => x.Lines)
            .SingleAsync(x => x.Id == batch.SettlementJournalEntryIdPayee);
        Assert.Contains(payerJournal.Lines, x => x.GlAccountId == apBId && x.Debit == 100m);
        Assert.Contains(payeeJournal.Lines, x => x.GlAccountId == arAId && x.Credit == 100m);
    }

    [PostgresFact]
    public async Task Unregistered_reciprocal_intercompany_journals_are_reported_and_not_eliminated()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var result = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));

        var orphanExceptions = result.IntercompanyExceptions
            .Where(x => x.AccountCode.StartsWith("IC-ORPHAN-")).ToList();
        Assert.Equal(2, orphanExceptions.Count);
        Assert.All(orphanExceptions, x => Assert.Contains("no IntercompanyTransaction", x.Reason));
        Assert.Equal(0m, result.TotalEliminations);
        var intercompanyLine = Assert.Single(result.Lines, x => x.Code == "IC-100");
        Assert.Equal(0m, intercompanyLine.ConsolidatedAmount);
        Assert.All(result.PeriodEvidence, x => Assert.True(x.IsGroupPeriodAligned));

        var profitLoss = await service.ConsolidateIncomeStatementAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        Assert.Equal(100m, profitLoss.TotalRevenue);
        Assert.Equal(100m, profitLoss.TotalExpenses);
        Assert.Equal(0m, profitLoss.NetProfit);
        Assert.Equal(2, profitLoss.Exceptions.Count);
        Assert.All(profitLoss.Exceptions, x => Assert.Contains("no registered source/mirror", x.Reason));
        Assert.Equal(100m, Assert.Single(profitLoss.RevenueLines).ConsolidatedAmount);
        Assert.Equal(100m, Assert.Single(profitLoss.ExpenseLines).ConsolidatedAmount);
    }

    [PostgresFact]
    public async Task Reciprocal_intercompany_balances_are_eliminated_after_functional_currency_translation()
    {
        await using var db = await TestDb.CreateAsync();
        // Seller records USD 100; buyer records EUR 50. At USD 2 per EUR,
        // the reciprocal balances are equal in the group's reporting currency.
        var group = await SeedGroupAsync(db, 50m, buyerCurrency: "EUR", buyerToGroupRate: 2m, addMatchedTransaction: true);

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var result = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));

        Assert.Empty(result.IntercompanyExceptions);
        Assert.Equal(200m, result.TotalEliminations);
        var intercompanyLine = Assert.Single(result.Lines, x => x.Code == "IC-100");
        Assert.Equal(0m, intercompanyLine.ConsolidatedAmount);
        var revenueLine = Assert.Single(result.Lines, x => x.Code == "4000");
        Assert.Equal(-100m, revenueLine.GroupAmount);
        Assert.Equal(0m, revenueLine.ConsolidatedAmount);
        Assert.Equal(100m, revenueLine.EliminatedAmount);
        var expenseLine = Assert.Single(result.Lines, x => x.Code == "5000");
        Assert.Equal(100m, expenseLine.GroupAmount);
        Assert.Equal(0m, expenseLine.ConsolidatedAmount);
        Assert.Equal(-100m, expenseLine.EliminatedAmount);
        var buyerRateEvidence = Assert.Single(result.RateEvidence, x =>
            x.CompanyId == group.CompanyBId && x.EffectiveDate == new DateTime(2026, 1, 31));
        Assert.Equal("EUR", buyerRateEvidence.FromCurrency);
        Assert.Equal("USD", buyerRateEvidence.ToCurrency);
        Assert.Equal(2m, buyerRateEvidence.AppliedRate);
        Assert.Equal("TEST/IC/2026-01-01", buyerRateEvidence.SourceReference);

        var consolidatedProfitLoss = await service.ConsolidateIncomeStatementAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        Assert.Equal("USD", consolidatedProfitLoss.PresentationCurrency);
        Assert.Equal(0m, consolidatedProfitLoss.TotalRevenue);
        Assert.Equal(0m, consolidatedProfitLoss.TotalExpenses);
        Assert.Equal(0m, consolidatedProfitLoss.NetProfit);
        Assert.Equal(100m, Assert.Single(consolidatedProfitLoss.RevenueLines).GroupAmount);
        Assert.Equal(100m, Assert.Single(consolidatedProfitLoss.ExpenseLines).GroupAmount);
        Assert.Empty(consolidatedProfitLoss.Exceptions);
        Assert.Equal(0m, Assert.Single(consolidatedProfitLoss.RevenueLines).ConsolidatedAmount);
        Assert.Equal(0m, Assert.Single(consolidatedProfitLoss.ExpenseLines).ConsolidatedAmount);
    }

    [PostgresFact]
    public async Task Duplicate_intercompany_journal_ownership_blocks_group_profit_and_loss_elimination()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m, addMatchedTransaction: true);

        await using (var context = db.NewContext(null))
        {
            var original = await context.IntercompanyTransactions.IgnoreQueryFilters()
                .SingleAsync(x => x.FromCompanyId == group.CompanyAId && x.ToCompanyId == group.CompanyBId);
            context.IntercompanyTransactions.Add(new IntercompanyTransaction
            {
                CompanyId = original.CompanyId,
                FromCompanyId = original.FromCompanyId,
                ToCompanyId = original.ToCompanyId,
                TransactionDate = original.TransactionDate,
                Description = "Duplicate ownership acceptance fixture",
                Amount = original.Amount,
                Currency = original.Currency,
                Status = IntercompanyStatus.Matched,
                SourceJournalEntryId = original.SourceJournalEntryId,
                MirrorJournalEntryId = original.MirrorJournalEntryId
            });
            await context.SaveChangesAsync();
        }

        await using var reporting = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(reporting, new ReportingService(reporting), new GroupScopeService(reporting));
        var position = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));
        Assert.Equal(0m, position.TotalEliminations);
        Assert.Contains(position.IntercompanyExceptions, exception =>
            exception.Reason.Contains("linked by more than one intercompany transaction", StringComparison.OrdinalIgnoreCase));
        var intercompanyBalance = Assert.Single(position.Lines, line => line.Code == "IC-100");
        Assert.Equal(0m, intercompanyBalance.EliminatedAmount);

        var result = await service.ConsolidateIncomeStatementAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        Assert.Equal(100m, result.TotalRevenue);
        Assert.Equal(100m, result.TotalExpenses);
        Assert.Equal(0m, result.NetProfit);
        Assert.Equal(2, result.Exceptions.Count);
        Assert.All(result.Exceptions, exception =>
            Assert.Contains("linked by more than one intercompany transaction", exception.Reason));
        Assert.Equal(100m, Assert.Single(result.RevenueLines).ConsolidatedAmount);
        Assert.Equal(100m, Assert.Single(result.ExpenseLines).ConsolidatedAmount);
    }

    [PostgresFact]
    public async Task Cross_currency_intercompany_difference_is_not_hidden_by_elimination()
    {
        await using var db = await TestDb.CreateAsync();
        // USD 100 receivable versus EUR 49 payable translated at USD 2/EUR = USD 98.
        var group = await SeedGroupAsync(db, 49m, buyerCurrency: "EUR", buyerToGroupRate: 2m, addMatchedTransaction: true);

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var result = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));

        Assert.Equal(2, result.IntercompanyExceptions.Count);
        var exception = Assert.Single(result.IntercompanyExceptions, x => x.AccountCode == "IC-100");
        Assert.Equal(2m, exception.Difference);
        var pnlException = Assert.Single(result.IntercompanyExceptions, x => x.AccountCode.StartsWith("IC-TXN-"));
        Assert.Equal(-2m, pnlException.Difference);
        Assert.Equal(0m, result.TotalEliminations);
        var intercompanyLine = Assert.Single(result.Lines, x => x.Code == "IC-100");
        Assert.Equal(2m, intercompanyLine.ConsolidatedAmount);
        var revenueLine = Assert.Single(result.Lines, x => x.Code == "4000");
        Assert.Equal(-100m, revenueLine.ConsolidatedAmount);
        var expenseLine = Assert.Single(result.Lines, x => x.Code == "5000");
        Assert.Equal(98m, expenseLine.ConsolidatedAmount);
        Assert.Contains("do not agree", exception.Reason);
        Assert.Contains("do not agree", pnlException.Reason);

        var consolidatedProfitLoss = await service.ConsolidateIncomeStatementAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        Assert.Single(consolidatedProfitLoss.Exceptions);
        Assert.Equal(100m, consolidatedProfitLoss.TotalRevenue);
        Assert.Equal(98m, consolidatedProfitLoss.TotalExpenses);
        Assert.Equal(2m, consolidatedProfitLoss.NetProfit);
        Assert.Equal(100m, Assert.Single(consolidatedProfitLoss.RevenueLines).ConsolidatedAmount);
        Assert.Equal(98m, Assert.Single(consolidatedProfitLoss.ExpenseLines).ConsolidatedAmount);
    }

    [PostgresFact]
    public async Task Unmatched_intercompany_balances_are_reported_and_neither_side_is_eliminated()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 95m);

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var result = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));

        var exception = Assert.Single(result.IntercompanyExceptions, x => x.AccountCode == "IC-100");
        Assert.Equal(2, result.IntercompanyExceptions.Count(x => x.AccountCode.StartsWith("IC-ORPHAN-")));
        if (exception.CompanyAId == group.CompanyAId)
        {
            Assert.Equal(100m, exception.CompanyABalance);
            Assert.Equal(-95m, exception.CompanyBBalance);
        }
        else
        {
            Assert.Equal(-95m, exception.CompanyABalance);
            Assert.Equal(100m, exception.CompanyBBalance);
        }
        Assert.Equal(5m, exception.Difference);
        Assert.Equal(0m, result.TotalEliminations);
        var intercompanyLine = Assert.Single(result.Lines, x => x.Code == "IC-100");
        Assert.Equal(5m, intercompanyLine.ConsolidatedAmount);
        Assert.Contains("do not agree", exception.Reason);
    }
    [PostgresFact]
    public async Task Consolidation_is_blocked_when_a_group_entity_has_a_different_reporting_window()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);

        await using (var subsidiary = db.NewContext(group.CompanyBId, tenantId: group.TenantId))
        {
            var period = await subsidiary.AccountingPeriods.SingleAsync();
            period.EndDate = new DateTime(2026, 2, 28);
            await subsidiary.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31)));

        Assert.Contains("group reporting-period policy", error.Message);
        Assert.Contains("Intercompany Buyer", error.Message);
    }

    [PostgresFact]
    public async Task Unmatched_and_unlinked_intercompany_transactions_are_reported_without_pnl_elimination()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);

        await using (var source = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            source.IntercompanyTransactions.AddRange(
                new IntercompanyTransaction
                {
                    CompanyId = group.CompanyAId,
                    FromCompanyId = group.CompanyAId,
                    ToCompanyId = group.CompanyBId,
                    TransactionDate = new DateTime(2026, 1, 15),
                    Description = "Unmatched intercompany transaction",
                    Amount = 100m,
                    Currency = "USD",
                    Status = IntercompanyStatus.Unmatched
                },
                new IntercompanyTransaction
                {
                    CompanyId = group.CompanyAId,
                    FromCompanyId = group.CompanyAId,
                    ToCompanyId = group.CompanyBId,
                    TransactionDate = new DateTime(2026, 1, 16),
                    Description = "Matched status without journal links",
                    Amount = 75m,
                    Currency = "USD",
                    Status = IntercompanyStatus.Matched,
                    SourceJournalEntryId = Guid.NewGuid()
                });
            await source.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var service = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var result = await service.ConsolidateAsync(group.ParentId, new DateTime(2026, 1, 31));

        var transactionExceptions = result.IntercompanyExceptions
            .Where(x => x.AccountCode.StartsWith("IC-TXN-")).ToList();
        Assert.Equal(2, transactionExceptions.Count);
        Assert.Contains(transactionExceptions, x => x.Reason.Contains("unmatched"));
        Assert.Contains(transactionExceptions, x => x.Reason.Contains("missing its source/mirror"));
        Assert.Equal(0m, result.TotalEliminations);
        Assert.Equal(2, result.IntercompanyExceptions.Count(x => x.AccountCode.StartsWith("IC-ORPHAN-")));
    }


    [PostgresFact]
    public async Task Group_PPE_notes_exclude_revaluations_and_depreciation_after_reporting_period()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        var assetId = Guid.NewGuid();
        var secondEntityAssetId = Guid.NewGuid();
        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var assetAccount = new GlAccount
            {
                CompanyId = group.CompanyAId, Code = "PPE-ASSET", Name = "PPE asset",
                Type = GlAccountType.Asset, Currency = "USD"
            };
            var depreciationExpense = new GlAccount
            {
                CompanyId = group.CompanyAId, Code = "PPE-DEP-EXP", Name = "Depreciation expense",
                Type = GlAccountType.Expense, Currency = "USD"
            };
            var accumulatedDepreciation = new GlAccount
            {
                CompanyId = group.CompanyAId, Code = "PPE-ACC-DEP", Name = "Accumulated depreciation",
                Type = GlAccountType.Asset, Currency = "USD"
            };
            seed.GlAccounts.AddRange(assetAccount, depreciationExpense, accumulatedDepreciation);
            var category = new AssetCategory
            {
                CompanyId = group.CompanyAId, Name = "PPE test category",
                AssetAccountId = assetAccount.Id,
                DepreciationExpenseAccountId = depreciationExpense.Id,
                AccumulatedDepreciationAccountId = accumulatedDepreciation.Id
            };
            seed.AssetCategories.Add(category);
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = group.CompanyAId, AssetNo = "PPE-PERIOD-001",
                Name = "Shared group asset caption", CategoryId = category.Id,
                AcquisitionDate = new DateTime(2026, 1, 15), AcquisitionCost = 1000m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                CurrentNbv = 1000m, Status = AssetStatus.Active
            });
            seed.AssetRevaluations.AddRange(
                new AssetRevaluation
                {
                    CompanyId = group.CompanyAId, FixedAssetId = assetId,
                    RevaluationDate = new DateTime(2026, 1, 15),
                    NbvBeforeRevaluation = 1000m, FairValue = 1010m, SurplusAmount = 10m
                },
                new AssetRevaluation
                {
                    CompanyId = group.CompanyAId, FixedAssetId = assetId,
                    RevaluationDate = new DateTime(2026, 2, 15),
                    NbvBeforeRevaluation = 1010m, FairValue = 1030m, SurplusAmount = 20m
                });
            seed.DepreciationEntries.AddRange(
                new DepreciationEntry
                {
                    CompanyId = group.CompanyAId, FixedAssetId = assetId,
                    PeriodDate = new DateTime(2026, 1, 31), Amount = 5m, NbvAfter = 995m
                },
                new DepreciationEntry
                {
                    CompanyId = group.CompanyAId, FixedAssetId = assetId,
                    PeriodDate = new DateTime(2026, 2, 28), Amount = 10m, NbvAfter = 985m
                });
            await seed.SaveChangesAsync();
        }
        await using (var secondEntity = db.NewContext(group.CompanyBId, tenantId: group.TenantId))
        {
            var assetAccount = new GlAccount
            {
                CompanyId = group.CompanyBId, Code = "PPE-ASSET", Name = "PPE asset",
                Type = GlAccountType.Asset, Currency = "USD"
            };
            var depreciationExpense = new GlAccount
            {
                CompanyId = group.CompanyBId, Code = "PPE-DEP-EXP", Name = "Depreciation expense",
                Type = GlAccountType.Expense, Currency = "USD"
            };
            var accumulatedDepreciation = new GlAccount
            {
                CompanyId = group.CompanyBId, Code = "PPE-ACC-DEP", Name = "Accumulated depreciation",
                Type = GlAccountType.Asset, Currency = "USD"
            };
            secondEntity.GlAccounts.AddRange(assetAccount, depreciationExpense, accumulatedDepreciation);
            var category = new AssetCategory
            {
                CompanyId = group.CompanyBId, Name = "PPE test category",
                AssetAccountId = assetAccount.Id,
                DepreciationExpenseAccountId = depreciationExpense.Id,
                AccumulatedDepreciationAccountId = accumulatedDepreciation.Id
            };
            secondEntity.AssetCategories.Add(category);
            secondEntity.FixedAssets.Add(new FixedAsset
            {
                Id = secondEntityAssetId, CompanyId = group.CompanyBId, AssetNo = "PPE-PERIOD-002",
                Name = "Shared group asset caption", CategoryId = category.Id,
                AcquisitionDate = new DateTime(2026, 1, 15), AcquisitionCost = 2000m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                CurrentNbv = 2000m, Status = AssetStatus.Active
            });
            await secondEntity.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(
            ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);

        var pack = await service.GetStatementPackAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        Assert.False(pack.Reconciliation.IsComplete);
        Assert.Contains(pack.CompletionLimitations, x =>
            x.Contains("Group note translation remains incomplete", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "IPSAS-BUDGET-COMPARISON");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "IFRS-18-PRESENTATION-MPM");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "IFRS-SME-GROUP-AND-NOTES");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "IFRS-SME-THIRD-EDITION-TRANSITION");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "US-GAAP-ASC-810-CONSOLIDATION");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "US-GAAP-606-842-REVENUE-LEASES");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x => x.Code == "IPSAS-24-BUDGET");

        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "FX-TRANSLATION" && x.Required);
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "INTERCOMPANY-ELIMINATIONS" && x.Required);
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "GROUP-IFRS10-CONTROL-NCI" &&
            x.Status == "Applicability review required");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "GROUP-IFRS-SME-SECTION9" &&
            x.Status == "Applicability review required");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "GROUP-US-GAAP-ASC810-VIE" &&
            x.Status == "Applicability review required");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "GROUP-IPSAS35-36-37" &&
            x.Status == "Applicability review required");
        Assert.Contains(pack.QualitativeDisclosureChecklist, x =>
            x.Scope == "Group" && x.Code == "FX-TRANSLATION" && x.Status == "Missing");

        var revaluations = pack.Notes.TranslatedAmounts
            .Where(x => x.CompanyId == group.CompanyAId && x.Schedule == "PPE revaluation movement").ToList();
        var depreciation = pack.Notes.TranslatedAmounts
            .Where(x => x.CompanyId == group.CompanyAId && x.Schedule == "PPE depreciation movement").ToList();
        Assert.Single(revaluations);
        Assert.Equal(10m, revaluations[0].FunctionalAmount);
        Assert.Single(depreciation);
        Assert.Equal(5m, depreciation[0].FunctionalAmount);

        var consolidatedRevaluation = Assert.Single(pack.Notes.ConsolidatedAmounts,
            x => x.Schedule == "PPE revaluation movement" &&
                x.Description == assetId.ToString());
        Assert.Equal(pack.PresentationCurrency, consolidatedRevaluation.PresentationCurrency);
        Assert.Equal(revaluations.Sum(x => x.PresentationAmount), consolidatedRevaluation.PresentationAmount);
        Assert.Equal(1, consolidatedRevaluation.ContributingEntityCount);
        var consolidatedDepreciation = Assert.Single(pack.Notes.ConsolidatedAmounts,
            x => x.Schedule == "PPE depreciation movement" &&
                x.Description == assetId.ToString());
        Assert.Equal(depreciation.Sum(x => x.PresentationAmount), consolidatedDepreciation.PresentationAmount);

        var consolidatedAdditions = Assert.Single(pack.Notes.ConsolidatedAmounts,
            x => x.Schedule == "PPE additions" && x.Description == "Shared group asset caption");
        Assert.Equal(2, consolidatedAdditions.ContributingEntityCount);
        Assert.Equal(3000m, consolidatedAdditions.PresentationAmount);
    }

    [PostgresFact]
    public async Task Group_notes_reject_posted_invoice_without_same_company_source_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            seed.GlAccounts.Add(new GlAccount
            {
                CompanyId = group.CompanyAId, Code = "BANK-AGEING", Name = "Bank",
                Type = GlAccountType.Asset, Currency = "USD", IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            });
            var customer = new Customer { CompanyId = group.CompanyAId, Code = "AGEING-CUST", Name = "Ageing customer", Currency = "USD", IsActive = true };
            seed.Customers.Add(customer);
            seed.ArInvoices.Add(new ArInvoice
            {
                CompanyId = group.CompanyAId, CustomerId = customer.Id, InvoiceNo = "AGEING-NO-JOURNAL",
                InvoiceDate = new DateTime(2026, 1, 10), DueDate = new DateTime(2026, 1, 31),
                Currency = "USD", Status = InvoiceStatus.Posted, Subtotal = 100m, Outstanding = 100m
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);
        var pack = await service.GetStatementPackAsync(group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        Assert.Contains(pack.Notes.TranslationExceptions, x => x.Contains("AGEING-NO-JOURNAL") && x.Contains("posted source journal"));
        Assert.DoesNotContain(pack.Notes.TranslatedAmounts, x => x.Description == "AGEING-NO-JOURNAL");
        Assert.False(pack.Reconciliation.IsComplete);
    }
    [PostgresFact]
    public async Task Group_AR_ageing_retains_invoice_cancelled_after_the_reporting_date()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        Guid invoiceJournalId;
        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var period = await seed.AccountingPeriods.SingleAsync(x => x.CompanyId == group.CompanyAId);
            var receivable = new GlAccount { CompanyId = group.CompanyAId, Code = "AR-HIST-CONTROL",
                Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD" };
            var revenue = new GlAccount { CompanyId = group.CompanyAId, Code = "AR-HIST-REVENUE",
                Name = "Revenue", Type = GlAccountType.Income, Currency = "USD" };
            var customer = new Customer { CompanyId = group.CompanyAId, Code = "AR-HIST-CUSTOMER",
                Name = "Historical customer", Currency = "USD", IsActive = true };
            var invoiceJournal = new JournalEntry
            {
                CompanyId = group.CompanyAId, EntryNo = "AR-HIST-INVOICE-JE",
                Description = "Historical AR invoice", EntryDate = new DateTime(2026, 1, 10),
                PeriodId = period.Id, Source = JournalSource.AR, Reference = "AR-HIST-INVOICE",
                Status = JournalStatus.Reversed,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = receivable.Id, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = revenue.Id, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            };
            invoiceJournalId = invoiceJournal.Id;
            var reversal = new JournalEntry
            {
                CompanyId = group.CompanyAId, EntryNo = "AR-HIST-INVOICE-REV",
                Description = "Subsequent invoice cancellation", EntryDate = new DateTime(2026, 2, 5),
                PeriodId = period.Id, Source = JournalSource.AR, Reference = "AR-HIST-INVOICE",
                ReversalOfId = invoiceJournal.Id, Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = receivable.Id, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = revenue.Id, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            };
            seed.GlAccounts.AddRange(receivable, revenue);
            seed.Customers.Add(customer);
            seed.JournalEntries.AddRange(invoiceJournal, reversal);
            seed.ArInvoices.Add(new ArInvoice
            {
                CompanyId = group.CompanyAId, CustomerId = customer.Id, InvoiceNo = "AR-HIST-INVOICE",
                InvoiceDate = new DateTime(2026, 1, 10), DueDate = new DateTime(2026, 1, 31),
                Currency = "USD", Status = InvoiceStatus.Cancelled, Subtotal = 100m,
                Total = 100m, Outstanding = 0m, JournalEntryId = invoiceJournal.Id
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(
            ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);
        var pack = await service.GetStatementPackAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        var translated = Assert.Single(pack.Notes.TranslatedAmounts,
            x => x.CompanyId == group.CompanyAId &&
                 x.Schedule == "Trade receivables ageing - Current" &&
                 x.Description == "Historical customer");
        Assert.Equal(100m, translated.FunctionalAmount);
        Assert.Equal(100m, translated.PresentationAmount);
        Assert.Equal(invoiceJournalId, (await ctx.ArInvoices.IgnoreQueryFilters()
            .SingleAsync(x => x.InvoiceNo == "AR-HIST-INVOICE")).JournalEntryId);
    }

    [PostgresFact]
    public async Task Group_notes_reject_allocations_without_posted_receipt_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var journal = await seed.JournalEntries.Include(x => x.Lines)
                .SingleAsync(j => j.EntryNo == "JE-IC-SELL");
            var invoiceJournal = new JournalEntry
            {
                CompanyId = group.CompanyAId, EntryNo = "ALLOC-INVOICE-JE",
                EntryDate = new DateTime(2026, 1, 10), PeriodId = journal.PeriodId,
                Source = JournalSource.AR, Reference = "ALLOC-INVOICE", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = journal.Lines.First().GlAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = journal.Lines.Last().GlAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            };
            var customer = new Customer { CompanyId = group.CompanyAId, Code = "ALLOC-CUST", Name = "Allocation customer", Currency = "USD" };
            var invoice = new ArInvoice
            {
                CompanyId = group.CompanyAId, CustomerId = customer.Id, InvoiceNo = "ALLOC-INVOICE",
                InvoiceDate = new DateTime(2026, 1, 10), DueDate = new DateTime(2026, 1, 31),
                Currency = "USD", Status = InvoiceStatus.Posted, Subtotal = 100m, Total = 100m,
                Outstanding = 100m, JournalEntryId = invoiceJournal.Id
            };
            var receipt = new ArReceipt
            {
                CompanyId = group.CompanyAId, CustomerId = customer.Id, ReceiptNo = "UNPOSTED-RECEIPT",
                ReceiptDate = new DateTime(2026, 1, 20), Currency = "USD", Amount = 10m
            };
            seed.Customers.Add(customer);
            seed.JournalEntries.Add(invoiceJournal);
            seed.ArInvoices.Add(invoice);
            seed.ArReceipts.Add(receipt);
            seed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                ArReceiptId = receipt.Id, ArInvoiceId = invoice.Id, AmountApplied = 10m
            });
            seed.GlAccounts.Add(new GlAccount
            {
                CompanyId = group.CompanyAId, Code = "BANK-ALLOC", Name = "Bank",
                Type = GlAccountType.Asset, Currency = "USD", IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetStatementPackAsync(group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31)));
        Assert.Contains("AR ageing is blocked by receipt allocations", exception.Message, StringComparison.Ordinal);
    }
    [PostgresFact]
    public async Task Group_intercompany_note_retains_exact_source_and_mirror_journal_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m, addMatchedTransaction: true);

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var transaction = await ctx.IntercompanyTransactions.IgnoreQueryFilters()
            .SingleAsync(x => x.FromCompanyId == group.CompanyAId && x.ToCompanyId == group.CompanyBId);
        var source = await ctx.JournalEntries.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == transaction.SourceJournalEntryId);
        var mirror = await ctx.JournalEntries.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == transaction.MirrorJournalEntryId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(
            ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);

        var pack = await service.GetStatementPackAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        var disclosure = Assert.Single(pack.Notes.IntraGroupTransactions,
            x => x.TransactionId == transaction.Id);
        Assert.Equal(source.Id, disclosure.SourceJournalEntryId);
        Assert.Equal(mirror.Id, disclosure.MirrorJournalEntryId);
        Assert.Equal("Posted", disclosure.SourceJournalEvidenceStatus);
        Assert.Equal("Posted", disclosure.MirrorJournalEvidenceStatus);
    }

    [PostgresFact]
    public async Task Group_intercompany_note_blocks_wrong_company_and_missing_mirror_journal_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m, addMatchedTransaction: true);

        await using (var seed = db.NewContext(group.ParentId, tenantId: group.TenantId))
        {
            var transaction = await seed.IntercompanyTransactions.IgnoreQueryFilters()
                .SingleAsync(x => x.FromCompanyId == group.CompanyAId && x.ToCompanyId == group.CompanyBId);
            var buyerJournal = await seed.JournalEntries.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyBId && x.EntryNo == "JE-IC-BUY");
            transaction.SourceJournalEntryId = buyerJournal.Id;
            transaction.MirrorJournalEntryId = null;
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(ctx, new ReportingService(ctx), new GroupScopeService(ctx));
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var notes = new NotesToFinancialStatementsService(ctx, new ArService(ctx, gl), new ApService(ctx, gl));
        var service = new GroupFinancialStatementPackService(
            ctx, consolidation, new GroupCashFlowStatementService(ctx, consolidation), notes);

        var pack = await service.GetStatementPackAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        var disclosure = Assert.Single(pack.Notes.IntraGroupTransactions);
        Assert.Equal("Wrong company", disclosure.SourceJournalEvidenceStatus);
        Assert.Equal("Missing link", disclosure.MirrorJournalEvidenceStatus);
        Assert.Contains(pack.Notes.TranslationExceptions,
            x => x.Contains("same-company posted source/mirror journal pair"));
    }

    [PostgresFact]
    public async Task Group_cash_flow_statement_applies_IAS7_interest_and_dividend_natures_across_members()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        var cashId = Guid.NewGuid();
        var interestPaidId = Guid.NewGuid();
        var interestReceivedId = Guid.NewGuid();
        var dividendsPaidId = Guid.NewGuid();
        var dividendsReceivedId = Guid.NewGuid();

        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var period = await seed.AccountingPeriods.SingleAsync(x => x.CompanyId == group.CompanyAId);
            var priorPeriod = new AccountingPeriod
            {
                CompanyId = group.CompanyAId, Year = 2025, PeriodNo = 12,
                StartDate = new DateTime(2025, 12, 1), EndDate = new DateTime(2025, 12, 31)
            };
            seed.AccountingPeriods.Add(priorPeriod);
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = group.CompanyAId, Code = "IAS7-GROUP-BANK", Name = "Group bank", Type = GlAccountType.Asset, Currency = "USD", IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = interestPaidId, CompanyId = group.CompanyAId, Code = "IAS7-GROUP-INT-P", Name = "Interest paid", Type = GlAccountType.Expense, Currency = "USD", CashFlowCategory = CashFlowCategory.InterestPaid },
                new GlAccount { Id = interestReceivedId, CompanyId = group.CompanyAId, Code = "IAS7-GROUP-INT-R", Name = "Interest received", Type = GlAccountType.Income, Currency = "USD", CashFlowCategory = CashFlowCategory.InterestReceived },
                new GlAccount { Id = dividendsPaidId, CompanyId = group.CompanyAId, Code = "IAS7-GROUP-DIV-P", Name = "Dividends paid", Type = GlAccountType.Equity, Currency = "USD", CashFlowCategory = CashFlowCategory.DividendsPaid },
                new GlAccount { Id = dividendsReceivedId, CompanyId = group.CompanyAId, Code = "IAS7-GROUP-DIV-R", Name = "Dividends received", Type = GlAccountType.Income, Currency = "USD", CashFlowCategory = CashFlowCategory.DividendsReceived });
            seed.TenantJurisdictions.Add(new TenantJurisdiction
            {
                TenantId = group.TenantId, CompanyId = group.ParentId, CountryCode = "ZW",
                FunctionalCurrency = "USD", ReportingFramework = "IFRS", IsPrimary = true,
                ConfigurationStatus = "Verified"
            });
            seed.BankAccounts.Add(new BankAccount
            {
                CompanyId = group.CompanyAId, Name = "Group test bank", AccountNo = "IAS7-GROUP-001",
                BankName = "Test Bank", Currency = "USD", GlAccountId = cashId, CurrentBalance = 1010m
            });

            var entries = new[]
            {
                new JournalEntry { CompanyId = group.CompanyAId, PeriodId = priorPeriod.Id, EntryNo = "IAS7-GROUP-OPEN", EntryDate = new DateTime(2025, 12, 31), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { CompanyId = group.CompanyAId, PeriodId = period.Id, EntryNo = "IAS7-GROUP-INT-P", EntryDate = new DateTime(2026, 1, 5), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { CompanyId = group.CompanyAId, PeriodId = period.Id, EntryNo = "IAS7-GROUP-INT-R", EntryDate = new DateTime(2026, 1, 10), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { CompanyId = group.CompanyAId, PeriodId = period.Id, EntryNo = "IAS7-GROUP-DIV-P", EntryDate = new DateTime(2026, 1, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { CompanyId = group.CompanyAId, PeriodId = period.Id, EntryNo = "IAS7-GROUP-DIV-R", EntryDate = new DateTime(2026, 1, 20), Source = JournalSource.Manual, Status = JournalStatus.Posted }
            };
            seed.JournalEntries.AddRange(entries);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = entries[0].Id, GlAccountId = cashId, Debit = 1000m, BaseDebit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[0].Id, GlAccountId = dividendsPaidId, Credit = 1000m, BaseCredit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[1].Id, GlAccountId = interestPaidId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[1].Id, GlAccountId = cashId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[2].Id, GlAccountId = cashId, Debit = 15m, BaseDebit = 15m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[2].Id, GlAccountId = interestReceivedId, Credit = 15m, BaseCredit = 15m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[3].Id, GlAccountId = dividendsPaidId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[3].Id, GlAccountId = cashId, Credit = 20m, BaseCredit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[4].Id, GlAccountId = cashId, Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = entries[4].Id, GlAccountId = dividendsReceivedId, Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using (var policyContext = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var policyService = new Ifrs18PresentationService(policyContext, new AuditService(policyContext));
            var preparer = Guid.NewGuid();
            var approver = Guid.NewGuid();
            var draft = await policyService.CreateIas7CashFlowPolicyDraftAsync(
                group.CompanyAId, preparer, "Financing", "Investing", "Investing", "Financing",
                new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
                "Classify interest and dividend cash flows consistently by their elected IAS 7 activity.",
                new[] { "IAS7-GROUP-POLICY-APPROVAL", "IAS7-GROUP-POLICY-SUPPORT" });
            await policyService.ApproveIas7CashFlowPolicyDraftAsync(group.CompanyAId, draft.Id, approver);
        }

        await using var reporting = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(reporting, new ReportingService(reporting), new GroupScopeService(reporting));
        var ifrs18Presentation = new Ifrs18PresentationService(reporting, new AuditService(reporting));
        var frameworkRules = new FrameworkAccountingRuleService(reporting, new AuditService(reporting));
        var service = new GroupCashFlowStatementService(reporting, consolidation,
            ifrs18Presentation: ifrs18Presentation, frameworkRules: frameworkRules);
        var result = await service.GetStatementAsync(
            group.ParentId, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));

        Assert.Equal(0m, result.NetCashFromOperating);
        Assert.Equal(40m, result.NetCashFromInvesting);
        Assert.Equal(-30m, result.NetCashFromFinancing);
        Assert.Equal(10m, result.NetIncreaseInCash);
        Assert.Equal(1000m, result.CashAtStart);
        Assert.Equal(1010m, result.CashAtEnd);
        Assert.Equal(0m, result.ReconciliationDifference);
        // This fixture exercises interest/dividend classification, not tax-register publication.
        // Missing independently published tax evidence must remain visible, not silently bypassed.
        Assert.NotEmpty(result.ClassificationExceptions);
        Assert.All(result.ClassificationExceptions, exception =>
            Assert.Contains("One independently published income-tax source register for the exact reporting period is required.", exception));
    }

    [PostgresFact]
    public async Task Intercompany_mirror_uses_its_own_ap_journal_identity()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        Guid invoiceId;
        await using (var seed = db.NewContext(null))
        {
            var period = await seed.AccountingPeriods.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyBId);
            period.Status = PeriodStatus.Open;
            var payable = await seed.GlAccounts.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyBId && x.Code == "IC-100");
            var expense = await seed.GlAccounts.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyBId && x.Code == "5000");
            var customer = new Customer { CompanyId = group.CompanyAId, Code = "MIRROR-C",
                Name = "Mirror customer", Currency = "USD", LinkedCompanyId = group.CompanyBId, IsActive = true };
            seed.Customers.Add(customer);
            seed.Suppliers.Add(new Supplier { CompanyId = group.CompanyBId, Code = "MIRROR-S",
                Name = "Mirror supplier", Currency = "USD", LinkedCompanyId = group.CompanyAId,
                ApAccountId = payable.Id, IsActive = true });
            seed.InterCompanyRules.Add(new InterCompanyRule { CompanyId = group.CompanyAId,
                FromCompanyId = group.CompanyAId, ToCompanyId = group.CompanyBId,
                DefaultSenderArAccountId = group.IntercompanyAccountId, DefaultReceiverApAccountId = expense.Id,
                IsActive = true });
            var journal = await seed.JournalEntries.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyAId && x.EntryNo == "JE-IC-SELL");
            var invoice = new ArInvoice { CompanyId = group.CompanyAId, CustomerId = customer.Id,
                InvoiceNo = "AR-MIRROR-TEST", InvoiceDate = new DateTime(2026, 1, 15),
                DueDate = new DateTime(2026, 1, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
                JournalEntryId = journal.Id };
            var income = await seed.GlAccounts.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == group.CompanyAId && x.Code == "4000");
            invoice.Lines.Add(new ArInvoiceLine { Description = "Service", Quantity = 1m,
                UnitPrice = 100m, LineSubtotal = 100m, LineTotal = 100m, GlAccountId = income.Id });
            seed.ArInvoices.Add(invoice);
            await seed.SaveChangesAsync();
            invoiceId = invoice.Id;
        }
        await using var context = db.NewContext(group.CompanyAId, tenantId: group.TenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var service = new InterCompanyService(context, gl, null!);
        var link = await service.CreateMirrorPostingAsync(group.CompanyAId, invoiceId);
        var mirror = await context.ApInvoices.IgnoreQueryFilters().SingleAsync(x => x.Id == link.MirrorApInvoiceId);
        var journalEntry = await context.JournalEntries.IgnoreQueryFilters().Include(x => x.Lines)
            .SingleAsync(x => x.Id == mirror.JournalEntryId);
        Assert.Equal(mirror.InvoiceNo, journalEntry.Reference);
        Assert.Contains(journalEntry.Lines, x => x.Narrative == "AP: " + mirror.InvoiceNo && x.Credit == 100m);
        Assert.Equal(link.Id, (await service.CreateMirrorPostingAsync(group.CompanyAId, invoiceId)).Id);
    }

    [PostgresFact]
    public async Task Group_cash_flow_rejects_historical_cash_journal_with_a_draft_reversal_sibling()
    {
        await using var db = await TestDb.CreateAsync();
        var group = await SeedGroupAsync(db, 100m);
        var cashId = Guid.NewGuid();

        await using (var seed = db.NewContext(group.CompanyAId, tenantId: group.TenantId))
        {
            var currentPeriod = await seed.AccountingPeriods.SingleAsync(x => x.CompanyId == group.CompanyAId);
            var priorPeriod = new AccountingPeriod
            {
                CompanyId = group.CompanyAId, Year = 2025, PeriodNo = 12,
                StartDate = new DateTime(2025, 12, 1), EndDate = new DateTime(2025, 12, 31)
            };
            seed.AccountingPeriods.Add(priorPeriod);
            seed.GlAccounts.Add(new GlAccount
            {
                Id = cashId, CompanyId = group.CompanyAId, Code = "IAS7-REVERSAL-BANK",
                Name = "Group bank", Type = GlAccountType.Asset, Currency = "USD",
                IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents
            });
            seed.TenantJurisdictions.Add(new TenantJurisdiction
            {
                TenantId = group.TenantId, CompanyId = group.ParentId, CountryCode = "ZW",
                FunctionalCurrency = "USD", ReportingFramework = "IFRS", IsPrimary = true,
                ConfigurationStatus = "Verified"
            });

            var opening = new JournalEntry
            {
                CompanyId = group.CompanyAId, PeriodId = priorPeriod.Id,
                EntryNo = "IAS7-REVERSAL-OPEN", EntryDate = new DateTime(2025, 12, 31),
                Source = JournalSource.Manual, Reference = "IAS7-REVERSAL-OPEN",
                Status = JournalStatus.Posted
            };
            var draftReversal = new JournalEntry
            {
                CompanyId = group.CompanyAId, PeriodId = currentPeriod.Id,
                EntryNo = "IAS7-REVERSAL-DRAFT", EntryDate = new DateTime(2026, 1, 5),
                Source = JournalSource.Manual, Reference = "IAS7-REVERSAL-OPEN",
                Status = JournalStatus.Draft, ReversalOfId = opening.Id
            };
            seed.JournalEntries.AddRange(opening, draftReversal);
            seed.JournalLines.Add(new JournalLine
            {
                JournalEntryId = opening.Id, GlAccountId = cashId,
                Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m
            });
            // The cash account's opening counterpart is deliberately non-cash and remains in
            // the same legal entity; the reversal sibling itself is the malformed evidence.
            var equity = await seed.GlAccounts.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.CompanyId == group.CompanyAId && x.Type == GlAccountType.Equity);
            if (equity == null)
            {
                equity = new GlAccount
                {
                    CompanyId = group.CompanyAId, Code = "IAS7-REVERSAL-EQUITY",
                    Name = "Opening equity", Type = GlAccountType.Equity,
                    Currency = "USD", CashFlowCategory = CashFlowCategory.Financing
                };
                seed.GlAccounts.Add(equity);
            }
            seed.JournalLines.Add(new JournalLine
            {
                JournalEntryId = opening.Id, GlAccountId = equity.Id,
                Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(group.ParentId, tenantId: group.TenantId);
        var consolidation = new ConsolidationService(
            context, new ReportingService(context), new GroupScopeService(context));
        var frameworkRules = new FrameworkAccountingRuleService(context, new AuditService(context));
        var service = new GroupCashFlowStatementService(
            context, consolidation, frameworkRules: frameworkRules);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetStatementAsync(group.ParentId,
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 31)));

        Assert.Contains("blocked", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

}
