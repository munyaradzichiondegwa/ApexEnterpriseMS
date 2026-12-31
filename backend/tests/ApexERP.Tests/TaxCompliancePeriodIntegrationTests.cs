using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class TaxCompliancePeriodIntegrationTests
{
    [PostgresFact]
    public async Task Tax_returns_include_the_whole_end_date_and_exclude_drafts_cancelled_and_next_day_invoices()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherCustomerId = Guid.NewGuid();
        var otherSupplierId = Guid.NewGuid();
        var companyPeriodId = Guid.NewGuid();
        var companyFebruaryPeriodId = Guid.NewGuid();
        var otherCompanyPeriodId = Guid.NewGuid();
        var arJournalId = Guid.NewGuid();
        var mismatchedVatJournalId = Guid.NewGuid();
        var apJournalId = Guid.NewGuid();
        var draftApReversalJournalId = Guid.NewGuid();
        var mismatchedApJournalId = Guid.NewGuid();
        var reversedApJournalId = Guid.NewGuid();
        var apReversalJournalId = Guid.NewGuid();
        var invalidReversalOriginalJournalId = Guid.NewGuid();
        var invalidReversalJournalId = Guid.NewGuid();
        var unlinkedApOriginalJournalId = Guid.NewGuid();
        var unlinkedApReversalJournalId = Guid.NewGuid();
        var standardVatCodeId = Guid.NewGuid();
        var tourismVatCodeId = Guid.NewGuid();
        var vatInputAccountId = Guid.NewGuid();
        var vatOutputAccountId = Guid.NewGuid();
        var arControlAccountId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var whtPayableAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var apControlAccountId = Guid.NewGuid();
        var otherArJournalId = Guid.NewGuid();
        var otherApJournalId = Guid.NewGuid();
        var draftArJournalId = Guid.NewGuid();
        var draftApJournalId = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var endAtMidnight = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var endOfDay = new DateTime(2026, 1, 31, 23, 59, 0, DateTimeKind.Utc);
        var nextDay = new DateTime(2026, 2, 1, 0, 1, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "Tax reporting tenant", IsActive = true },
                new CustomerOrganisation { Id = otherTenantId, Name = "Other tax tenant", IsActive = true });
            seed.Companies.AddRange(
                new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Tax reporting company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                },
                new Company
                {
                    Id = otherCompanyId, TenantId = otherTenantId, Name = "Other tax company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod
                {
                    Id = companyPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31)
                },
                new AccountingPeriod
                {
                    Id = companyFebruaryPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 2,
                    StartDate = new DateTime(2026, 2, 1), EndDate = new DateTime(2026, 2, 28)
                },
                new AccountingPeriod
                {
                    Id = otherCompanyPeriodId, CompanyId = otherCompanyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31)
                });
            seed.TaxCodes.AddRange(
                new TaxCode { Id = standardVatCodeId, CompanyId = companyId, Code = "VAT-STD", Name = "Standard VAT", Rate = 0.05m, Type = TaxType.VAT, EffectiveFrom = new DateTime(2026, 1, 1) },
                new TaxCode { Id = tourismVatCodeId, CompanyId = companyId, Code = "VAT-TOUR", Name = "Tourism VAT", Rate = 0.10m, Type = TaxType.VAT, EffectiveFrom = new DateTime(2026, 1, 1) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = vatInputAccountId, CompanyId = companyId, Code = "1410", Name = "VAT input", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = vatOutputAccountId, CompanyId = companyId, Code = "2200", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = arControlAccountId, CompanyId = companyId, Code = "1200", Name = "AR control", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = revenueAccountId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = whtPayableAccountId, CompanyId = companyId, Code = "2210", Name = "WHT payable", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = apControlAccountId, CompanyId = companyId, Code = "2100", Name = "AP control", Type = GlAccountType.Liability, Currency = "USD" });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = arJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AR-POSTED", Reference = "AR-END-DAY", EntryDate = endOfDay, Source = JournalSource.AR, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = mismatchedVatJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AR-VAT-MISMATCH", Reference = "AR-VAT-LINE-MISMATCH", EntryDate = endOfDay, Source = JournalSource.AR, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = apJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-POSTED", Reference = "AP-END-DAY", EntryDate = endOfDay, Source = JournalSource.AP, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = draftApReversalJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-DRAFT-REVERSAL", Reference = "AP-END-DAY",
                    EntryDate = endOfDay, Source = JournalSource.AP, Status = JournalStatus.Draft,
                    ReversalOfId = apJournalId
                },
                new JournalEntry
                {
                    Id = mismatchedApJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-MISMATCHED-VAT", Reference = "AP-MISMATCHED-VAT", EntryDate = endOfDay,
                    Source = JournalSource.AP, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = otherArJournalId, CompanyId = otherCompanyId, PeriodId = otherCompanyPeriodId,
                    EntryNo = "TAX-OTHER-AR-POSTED", EntryDate = endOfDay, Source = JournalSource.AR, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = otherApJournalId, CompanyId = otherCompanyId, PeriodId = otherCompanyPeriodId,
                    EntryNo = "TAX-OTHER-AP-POSTED", EntryDate = endOfDay, Source = JournalSource.AP, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = draftArJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AR-DRAFT-JOURNAL", EntryDate = endOfDay, Source = JournalSource.AR, Status = JournalStatus.Draft
                },
                new JournalEntry
                {
                    Id = draftApJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-DRAFT-JOURNAL", EntryDate = endOfDay, Source = JournalSource.AP, Status = JournalStatus.Draft
                },
                new JournalEntry
                {
                    Id = reversedApJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-REVERSED", Reference = "AP-REVERSED", EntryDate = new DateTime(2026, 1, 10),
                    Source = JournalSource.AP, Status = JournalStatus.Reversed
                },
                new JournalEntry
                {
                    Id = apReversalJournalId, CompanyId = companyId, PeriodId = companyFebruaryPeriodId,
                    EntryNo = "TAX-AP-REVERSAL", Reference = "AP-REVERSED", EntryDate = new DateTime(2026, 2, 10),
                    Source = JournalSource.AP, Status = JournalStatus.Posted, ReversalOfId = reversedApJournalId
                },
                new JournalEntry
                {
                    Id = invalidReversalOriginalJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-INVALID-ORIGINAL", Reference = "AP-INVALID-REVERSAL",
                    EntryDate = new DateTime(2026, 1, 12), Source = JournalSource.AP, Status = JournalStatus.Reversed
                },
                new JournalEntry
                {
                    Id = invalidReversalJournalId, CompanyId = companyId, PeriodId = companyFebruaryPeriodId,
                    EntryNo = "TAX-AP-INVALID-REVERSAL", Reference = "AP-INVALID-REVERSAL",
                    EntryDate = new DateTime(2026, 2, 12), Source = JournalSource.AP, Status = JournalStatus.Posted,
                    ReversalOfId = invalidReversalOriginalJournalId
                },
                new JournalEntry
                {
                    Id = unlinkedApOriginalJournalId, CompanyId = companyId, PeriodId = companyPeriodId,
                    EntryNo = "TAX-AP-UNLINKED-ORIGINAL", Reference = "AP-UNLINKED-REVERSAL",
                    EntryDate = new DateTime(2026, 1, 20), Source = JournalSource.AP, Status = JournalStatus.Reversed
                },
                new JournalEntry
                {
                    Id = unlinkedApReversalJournalId, CompanyId = companyId, PeriodId = companyFebruaryPeriodId,
                    EntryNo = "TAX-AP-UNLINKED-COMPENSATION", Reference = "AP-UNLINKED-REVERSAL",
                    EntryDate = new DateTime(2026, 2, 15), Source = JournalSource.AP, Status = JournalStatus.Posted,
                    ReversalOfId = unlinkedApOriginalJournalId
                });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = arJournalId, GlAccountId = arControlAccountId, Debit = 115m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 115m },
                new JournalLine { JournalEntryId = arJournalId, GlAccountId = revenueAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = arJournalId, GlAccountId = vatOutputAccountId, Credit = 15m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 15m },
                new JournalLine { JournalEntryId = mismatchedVatJournalId, GlAccountId = arControlAccountId, Debit = 105m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 105m },
                new JournalLine { JournalEntryId = mismatchedVatJournalId, GlAccountId = revenueAccountId, Credit = 101m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 101m },
                // The journal is balanced, but the posted VAT control component is one unit short.
                new JournalLine { JournalEntryId = mismatchedVatJournalId, GlAccountId = vatOutputAccountId, Credit = 4m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 4m },
                new JournalLine { JournalEntryId = apJournalId, GlAccountId = expenseAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = apJournalId, GlAccountId = vatInputAccountId, Debit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m },
                new JournalLine { JournalEntryId = apJournalId, GlAccountId = whtPayableAccountId, Credit = 10m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 10m },
                new JournalLine { JournalEntryId = apJournalId, GlAccountId = apControlAccountId, Credit = 95m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 95m },
                // Balanced source journal, but its VAT control component does not equal the immutable invoice VAT amount.
                new JournalLine { JournalEntryId = mismatchedApJournalId, GlAccountId = expenseAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = mismatchedApJournalId, GlAccountId = vatInputAccountId, Debit = 49m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 49m },
                new JournalLine { JournalEntryId = mismatchedApJournalId, GlAccountId = apControlAccountId, Credit = 149m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 149m },
                new JournalLine { JournalEntryId = reversedApJournalId, GlAccountId = vatInputAccountId, Debit = 7m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 7m },
                new JournalLine { JournalEntryId = reversedApJournalId, GlAccountId = expenseAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = reversedApJournalId, GlAccountId = whtPayableAccountId, Credit = 3m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 3m },
                new JournalLine { JournalEntryId = reversedApJournalId, GlAccountId = apControlAccountId, Credit = 104m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 104m },
                new JournalLine { JournalEntryId = apReversalJournalId, GlAccountId = vatInputAccountId, Credit = 7m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 7m },
                new JournalLine { JournalEntryId = apReversalJournalId, GlAccountId = expenseAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = apReversalJournalId, GlAccountId = whtPayableAccountId, Debit = 3m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 3m },
                new JournalLine { JournalEntryId = apReversalJournalId, GlAccountId = apControlAccountId, Debit = 104m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 104m },
                new JournalLine { JournalEntryId = invalidReversalOriginalJournalId, GlAccountId = expenseAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = invalidReversalOriginalJournalId, GlAccountId = vatInputAccountId, Debit = 4m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 4m },
                new JournalLine { JournalEntryId = invalidReversalOriginalJournalId, GlAccountId = apControlAccountId, Credit = 104m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 104m },
                // Balanced reversal evidence, but it reverses only 3 of the original 4 VAT units.
                new JournalLine { JournalEntryId = invalidReversalJournalId, GlAccountId = expenseAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = invalidReversalJournalId, GlAccountId = vatInputAccountId, Credit = 3m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 3m },
                new JournalLine { JournalEntryId = invalidReversalJournalId, GlAccountId = apControlAccountId, Debit = 103m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 103m },
                new JournalLine { JournalEntryId = unlinkedApOriginalJournalId, GlAccountId = expenseAccountId, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = unlinkedApOriginalJournalId, GlAccountId = vatInputAccountId, Debit = 8m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 8m },
                new JournalLine { JournalEntryId = unlinkedApOriginalJournalId, GlAccountId = whtPayableAccountId, Credit = 2m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 2m },
                new JournalLine { JournalEntryId = unlinkedApOriginalJournalId, GlAccountId = apControlAccountId, Credit = 106m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 106m },
                new JournalLine { JournalEntryId = unlinkedApReversalJournalId, GlAccountId = expenseAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = unlinkedApReversalJournalId, GlAccountId = vatInputAccountId, Credit = 8m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 8m },
                new JournalLine { JournalEntryId = unlinkedApReversalJournalId, GlAccountId = whtPayableAccountId, Debit = 2m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 2m },
                new JournalLine { JournalEntryId = unlinkedApReversalJournalId, GlAccountId = apControlAccountId, Debit = 106m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 106m });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "TAX-CUSTOMER",
                Name = "Tax customer", Currency = "USD", IsActive = true
            });
            seed.Suppliers.AddRange(
                new Supplier
                {
                    Id = supplierId, CompanyId = companyId, Code = "TAX-SUPPLIER",
                    Name = "Tax supplier", Currency = "USD", WhtRate = 0.2m, IsActive = true
                },
                new Supplier
                {
                    Id = otherSupplierId, CompanyId = otherCompanyId, Code = "OTHER-TAX-SUPPLIER",
                    Name = "Other tax supplier", Currency = "USD", WhtRate = 0.5m, IsActive = true
                });
            seed.Customers.Add(new Customer
            {
                Id = otherCustomerId, CompanyId = otherCompanyId, Code = "OTHER-TAX-CUSTOMER",
                Name = "Other tax customer", Currency = "USD", IsActive = true
            });
            seed.ArInvoices.AddRange(
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-END-DAY", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, VatAmount = 15m, Total = 115m, Status = InvoiceStatus.Posted, JournalEntryId = arJournalId, VatOutputAccountId = vatOutputAccountId },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-VAT-LINE-MISMATCH", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, VatAmount = 5m, Total = 105m, Status = InvoiceStatus.Posted, JournalEntryId = mismatchedVatJournalId, VatOutputAccountId = vatOutputAccountId },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-NEXT-DAY", InvoiceDate = nextDay, DueDate = nextDay.AddDays(30), VatAmount = 99m, Status = InvoiceStatus.Posted },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-DRAFT", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 77m, Status = InvoiceStatus.Draft },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-CANCELLED", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 55m, Status = InvoiceStatus.Cancelled },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-POSTED-WITHOUT-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 50m, Status = InvoiceStatus.Posted },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-MISMATCHED-JOURNAL-REFERENCE", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 11m, Status = InvoiceStatus.Posted, JournalEntryId = arJournalId },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-DRAFT-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 40m, Status = InvoiceStatus.Posted, JournalEntryId = draftArJournalId },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-CROSS-COMPANY-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 60m, Status = InvoiceStatus.Posted, JournalEntryId = otherArJournalId });
            seed.ApInvoices.AddRange(
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-END-DAY", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 5m, WhtAmount = 10m, Subtotal = 100m, Status = InvoiceStatus.Posted, JournalEntryId = apJournalId, VatInputAccountId = vatInputAccountId, WhtPayableAccountId = whtPayableAccountId },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-MISMATCHED-VAT", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 50m, WhtAmount = 0m, Subtotal = 100m, Total = 150m, Status = InvoiceStatus.Posted, JournalEntryId = mismatchedApJournalId, VatInputAccountId = vatInputAccountId },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-REVERSED", InvoiceDate = new DateTime(2026, 1, 10), DueDate = new DateTime(2026, 2, 9), VatAmount = 7m, WhtAmount = 3m, Subtotal = 100m, Status = InvoiceStatus.Cancelled, JournalEntryId = reversedApJournalId, ReversalJournalEntryId = apReversalJournalId, VatInputAccountId = vatInputAccountId, WhtPayableAccountId = whtPayableAccountId, ReversedAtUtc = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc), ReversalReason = "Test reversal", ReversedBy = Guid.NewGuid() },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-INVALID-REVERSAL", InvoiceDate = new DateTime(2026, 1, 12), DueDate = new DateTime(2026, 2, 11), Currency = "USD", ExchangeRate = 1m, VatAmount = 4m, WhtAmount = 0m, Subtotal = 100m, Total = 104m, Status = InvoiceStatus.Cancelled, JournalEntryId = invalidReversalOriginalJournalId, ReversalJournalEntryId = invalidReversalJournalId, VatInputAccountId = vatInputAccountId, ReversedAtUtc = new DateTime(2026, 1, 25, 12, 0, 0, DateTimeKind.Utc), ReversalReason = "Invalid reversal fixture", ReversedBy = Guid.NewGuid() },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-UNLINKED-REVERSAL", InvoiceDate = new DateTime(2026, 1, 20), DueDate = new DateTime(2026, 2, 19), Currency = "USD", ExchangeRate = 1m, VatAmount = 8m, WhtAmount = 2m, Subtotal = 100m, Total = 106m, Status = InvoiceStatus.Cancelled, JournalEntryId = unlinkedApOriginalJournalId, VatInputAccountId = vatInputAccountId, WhtPayableAccountId = whtPayableAccountId },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-NEXT-DAY", InvoiceDate = nextDay, DueDate = nextDay.AddDays(30), VatAmount = 90m, WhtAmount = 9m, Subtotal = 900m, Status = InvoiceStatus.Posted },
                new ApInvoice { CompanyId = otherCompanyId, SupplierId = otherSupplierId, InvoiceNo = "AP-OTHER-TENANT", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 500m, WhtAmount = 250m, Subtotal = 500m, Status = InvoiceStatus.Posted, JournalEntryId = otherApJournalId },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-POSTED-WITHOUT-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 30m, WhtAmount = 20m, Subtotal = 200m, Status = InvoiceStatus.Posted },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-DRAFT-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 20m, WhtAmount = 5m, Subtotal = 50m, Status = InvoiceStatus.Posted, JournalEntryId = draftApJournalId },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-CROSS-COMPANY-JOURNAL", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 70m, WhtAmount = 7m, Subtotal = 70m, Status = InvoiceStatus.Posted, JournalEntryId = otherApJournalId });
            seed.ArInvoices.Add(new ArInvoice
            {
                CompanyId = otherCompanyId, CustomerId = otherCustomerId, InvoiceNo = "AR-OTHER-TENANT",
                InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 700m,
                Status = InvoiceStatus.Posted, JournalEntryId = otherArJournalId
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var tax = new TaxComplianceService(context);
        var vat = await tax.GenerateVatReturnAsync(companyId, start, endAtMidnight);
        var wht = await tax.GenerateWhtReportAsync(companyId, start, endAtMidnight);

        Assert.Equal(15m, vat.OutputVat);
        Assert.True(vat.Exceptions!.Count == 12,
            "Expected 12 tax exceptions; actual: " + string.Join(" | ", vat.Exceptions));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-UNLINKED-REVERSAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AR-POSTED-WITHOUT-JOURNAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AR-MISMATCHED-JOURNAL-REFERENCE", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AR-DRAFT-JOURNAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AR-CROSS-COMPANY-JOURNAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AR-VAT-LINE-MISMATCH", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-END-DAY", StringComparison.Ordinal) && x.Contains("reversal sibling", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-INVALID-REVERSAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-MISMATCHED-VAT", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-POSTED-WITHOUT-JOURNAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-DRAFT-JOURNAL", StringComparison.Ordinal));
        Assert.Contains(vat.Exceptions, x => x.Contains("AP-CROSS-COMPANY-JOURNAL", StringComparison.Ordinal));
        // The cancelled AP invoice still has an exact posted source journal and no
        // posted reversal. Cancellation metadata alone cannot erase its original tax
        // movement; retain the source-backed VAT/WHT amount and surface the exception.
        Assert.Equal(24m, vat.InputVat); // 5 active + 7 valid original + 4 non-exact reversal + 8 unlinked cancellation.
        Assert.Equal(-9m, vat.NetVatPayable);
        Assert.Equal(3, wht.Lines.Count);
        var unlinkedWht = Assert.Single(wht.Lines, x => x.InvoiceNo == "AP-UNLINKED-REVERSAL");
        Assert.Equal(2m, unlinkedWht.WhtAmount);
        Assert.False(unlinkedWht.IsReversal);
        Assert.Equal(7, wht.Exceptions.Count);
        Assert.Contains(wht.Exceptions, x => x.Contains("AP-UNLINKED-REVERSAL", StringComparison.Ordinal));
        var activeWht = Assert.Single(wht.Lines, x => x.InvoiceNo == "AP-END-DAY");
        Assert.Equal(100m, activeWht.GrossAmount);
        Assert.Equal(10m, activeWht.WhtAmount);
        Assert.Equal(0.1m, activeWht.WhtRate);
        Assert.False(activeWht.IsReversal);
        var originalWht = Assert.Single(wht.Lines, x => x.InvoiceNo == "AP-REVERSED");
        Assert.Equal(3m, originalWht.WhtAmount);
        Assert.False(originalWht.IsReversal); // January keeps the original; the exact reversal is in February.
        Assert.Contains(wht.Exceptions, x => x.Contains("AP-END-DAY", StringComparison.Ordinal) && x.Contains("reversal sibling", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(wht.Exceptions, x => x.Contains("AP-INVALID-REVERSAL", StringComparison.Ordinal));
        Assert.Contains(wht.Exceptions, x => x.Contains("AP-MISMATCHED-VAT", StringComparison.Ordinal));

        var februaryVat = await tax.GenerateVatReturnAsync(companyId,
            new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        Assert.Equal(-7m, februaryVat.InputVat);
        var februaryWht = await tax.GenerateWhtReportAsync(companyId,
            new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        var reversalWht = Assert.Single(februaryWht.Lines);
        Assert.Equal(3, februaryWht.Exceptions.Count);
        Assert.Contains(februaryWht.Exceptions, x => x.Contains("AP-NEXT-DAY", StringComparison.Ordinal));
        Assert.Contains(februaryWht.Exceptions, x => x.Contains("AP-INVALID-REVERSAL", StringComparison.Ordinal));
        Assert.Contains(februaryWht.Exceptions, x => x.Contains("AP-UNLINKED-REVERSAL", StringComparison.Ordinal));
        Assert.Equal("AP-REVERSED", reversalWht.InvoiceNo);
        Assert.Equal(-3m, reversalWht.WhtAmount);
        Assert.True(reversalWht.IsReversal);

        var reversedApInvoice = await context.ApInvoices.SingleAsync(x => x.InvoiceNo == "AP-REVERSED");
        var exactApInvoiceReversedAt = reversedApInvoice.ReversedAtUtc!.Value;
        reversedApInvoice.ReversedAtUtc = exactApInvoiceReversedAt.AddDays(-1);
        await context.SaveChangesAsync();
        var taxWithMismatchedApReversalDate = await tax.GenerateVatReturnAsync(companyId,
            new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        Assert.Equal(0m, taxWithMismatchedApReversalDate.InputVat);
        Assert.Contains(taxWithMismatchedApReversalDate.Exceptions,
            x => x.Contains("AP-REVERSED", StringComparison.Ordinal));
        reversedApInvoice.ReversedAtUtc = exactApInvoiceReversedAt;
        await context.SaveChangesAsync();

        await using (var tamperContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var invalidatedReversalLine = await tamperContext.JournalLines.FirstAsync(x =>
                x.JournalEntryId == apReversalJournalId && x.GlAccountId == vatInputAccountId);
            invalidatedReversalLine.Credit = 6m;
            invalidatedReversalLine.BaseCredit = 6m;
            var immutabilityError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => tamperContext.SaveChangesAsync());
            Assert.Contains("immutable", immutabilityError.Message, StringComparison.OrdinalIgnoreCase);
        }

        // The attempted mutation was rejected in an isolated context. The reporting context
        // remains clean and the valid February reversal remains visible in the tax return.
        var preservedReversalVat = await tax.GenerateVatReturnAsync(companyId,
            new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        Assert.Equal(-7m, preservedReversalVat.InputVat);
        var preservedWhtReport = await tax.GenerateWhtReportAsync(companyId,
            new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));
        var preservedReversalWht = Assert.Single(preservedWhtReport.Lines);
        Assert.Equal(2, preservedWhtReport.Exceptions.Count);
        Assert.Equal(-3m, preservedReversalWht.WhtAmount);
        Assert.True(preservedReversalWht.IsReversal);
    }


    [PostgresFact]
    public async Task Vat_return_deducts_only_exact_posted_AR_credit_note_journals_and_reports_exceptions()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var unbackedInvoiceId = Guid.NewGuid();
        var invoiceJournalId = Guid.NewGuid();
        var validCreditJournalId = Guid.NewGuid();
        var invalidCreditJournalId = Guid.NewGuid();
        var unbackedCreditJournalId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var vatAccountId = Guid.NewGuid();
        var standardVatCodeId = Guid.NewGuid();
        var tourismVatCodeId = Guid.NewGuid();
        var arControlAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var payableAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var date = new DateTime(2026, 4, 30, 15, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "AR VAT credit tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "AR VAT credit company", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId, Code = "VAT-CUST", Name = "VAT credit customer", Currency = "USD", IsActive = true });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 4, StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30) });
            seed.TaxCodes.AddRange(
                new TaxCode { Id = standardVatCodeId, CompanyId = companyId, Code = "VAT-STD", Name = "Standard VAT", Rate = 0.05m, Type = TaxType.VAT, EffectiveFrom = new DateTime(2026, 1, 1) },
                new TaxCode { Id = tourismVatCodeId, CompanyId = companyId, Code = "VAT-TOUR", Name = "Tourism VAT", Rate = 0.10m, Type = TaxType.VAT, EffectiveFrom = new DateTime(2026, 1, 1) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueAccountId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = vatAccountId, CompanyId = companyId, Code = "2200", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = arControlAccountId, CompanyId = companyId, Code = "1200", Name = "AR control", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Unexpected expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = payableAccountId, CompanyId = companyId, Code = "2100", Name = "Unexpected payable", Type = GlAccountType.Liability, Currency = "USD" });
            seed.ArInvoices.AddRange(new[] { new ArInvoice
            {
                Id = invoiceId, CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-VAT-001",
                InvoiceDate = new DateTime(2026, 4, 10), DueDate = new DateTime(2026, 5, 10),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, VatAmount = 15m,
                Total = 115m, Outstanding = 115m, Status = InvoiceStatus.Posted,
                JournalEntryId = invoiceJournalId, VatOutputAccountId = vatAccountId
            }, new ArInvoice
            {
                Id = unbackedInvoiceId, CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-VAT-UNBACKED",
                InvoiceDate = new DateTime(2026, 4, 11), DueDate = new DateTime(2026, 5, 11),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, VatAmount = 15m,
                Total = 115m, Outstanding = 115m, Status = InvoiceStatus.Posted,
                VatOutputAccountId = vatAccountId
            } });
            var invoiceJournal = new JournalEntry
            {
                Id = invoiceJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-VAT-001-JE", Reference = "AR-VAT-001",
                EntryDate = new DateTime(2026, 4, 10), Source = JournalSource.AR, Status = JournalStatus.Posted
            };
            var validJournal = new JournalEntry
            {
                Id = validCreditJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CN-001-JE", Reference = "CN-VAT-001",
                EntryDate = date, Source = JournalSource.AR, Status = JournalStatus.Posted
            };
            var invalidJournal = new JournalEntry
            {
                Id = invalidCreditJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CN-002-JE", Reference = "CN-VAT-002",
                EntryDate = date, Source = JournalSource.AR, Status = JournalStatus.Posted
            };
            var unbackedCreditJournal = new JournalEntry
            {
                Id = unbackedCreditJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CN-003-JE", Reference = "CN-VAT-003",
                EntryDate = date, Source = JournalSource.AR, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(invoiceJournal, validJournal, invalidJournal, unbackedCreditJournal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = arControlAccountId, Debit = 115m, BaseDebit = 115m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = revenueAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = vatAccountId, Credit = 5m, BaseCredit = 5m, Currency = "USD", ExchangeRate = 1m, TaxCodeId = standardVatCodeId },
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = vatAccountId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m, TaxCodeId = tourismVatCodeId },
                new JournalLine { JournalEntryId = validCreditJournalId, GlAccountId = revenueAccountId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = validCreditJournalId, GlAccountId = vatAccountId, Debit = 3m, BaseDebit = 3m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = validCreditJournalId, GlAccountId = arControlAccountId, Credit = 23m, BaseCredit = 23m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invalidCreditJournalId, GlAccountId = revenueAccountId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invalidCreditJournalId, GlAccountId = vatAccountId, Debit = 1m, BaseDebit = 1m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invalidCreditJournalId, GlAccountId = arControlAccountId, Credit = 11m, BaseCredit = 11m, Currency = "USD", ExchangeRate = 1m },
                // Balanced but unauthorised extra legs must not be hidden in the tax source journal.
                new JournalLine { JournalEntryId = invalidCreditJournalId, GlAccountId = expenseAccountId, Debit = 1m, BaseDebit = 1m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invalidCreditJournalId, GlAccountId = payableAccountId, Credit = 1m, BaseCredit = 1m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = unbackedCreditJournalId, GlAccountId = revenueAccountId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = unbackedCreditJournalId, GlAccountId = vatAccountId, Debit = 3m, BaseDebit = 3m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = unbackedCreditJournalId, GlAccountId = arControlAccountId, Credit = 23m, BaseCredit = 23m, Currency = "USD", ExchangeRate = 1m });
            seed.ArCreditNotes.AddRange(
                new ArCreditNote
                {
                    CompanyId = companyId, CreditNoteNo = "CN-VAT-001", ArInvoiceId = invoiceId,
                    CustomerId = customerId, Amount = 23m, Reason = "Approved partial VAT credit",
                    Status = "Posted", RevenueReversalAccountId = revenueAccountId,
                    ArControlAccountId = arControlAccountId, VatOutputAccountId = vatAccountId,
                    JournalEntryId = validCreditJournalId
                },
                new ArCreditNote
                {
                    CompanyId = companyId, CreditNoteNo = "CN-VAT-003", ArInvoiceId = unbackedInvoiceId,
                    CustomerId = customerId, Amount = 23m, Reason = "Credit note linked to invoice without original journal",
                    Status = "Posted", RevenueReversalAccountId = revenueAccountId,
                    ArControlAccountId = arControlAccountId, VatOutputAccountId = vatAccountId,
                    JournalEntryId = unbackedCreditJournalId
                },
                new ArCreditNote
                {
                    CompanyId = companyId, CreditNoteNo = "CN-VAT-004", ArInvoiceId = invoiceId,
                    CustomerId = customerId, Amount = 23m, Reason = "Posted credit note without journal link",
                    Status = "Posted", RevenueReversalAccountId = revenueAccountId,
                    ArControlAccountId = arControlAccountId, VatOutputAccountId = vatAccountId
                },
                new ArCreditNote
                {
                    CompanyId = companyId, CreditNoteNo = "CN-VAT-002", ArInvoiceId = invoiceId,
                    CustomerId = customerId, Amount = 11m, Reason = "Tampered balanced journal",
                    Status = "Posted", RevenueReversalAccountId = revenueAccountId,
                    ArControlAccountId = arControlAccountId, VatOutputAccountId = vatAccountId,
                    JournalEntryId = invalidCreditJournalId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var result = await new TaxComplianceService(context).GenerateVatReturnAsync(
            companyId, new DateTime(2026, 4, 1), new DateTime(2026, 4, 30));
        Assert.Equal(12m, result.OutputVat); // 15 original output VAT less the evidenced 3 credit-note VAT.
        Assert.Equal(12m, result.NetVatPayable);
        Assert.Equal(4, result.Exceptions!.Count);
        Assert.Contains(result.Exceptions, x => x.Contains("CN-VAT-002", StringComparison.Ordinal));
        Assert.Contains(result.Exceptions, x => x.Contains("CN-VAT-003", StringComparison.Ordinal));
        Assert.Contains(result.Exceptions, x => x.Contains("CN-VAT-004", StringComparison.Ordinal));
        Assert.All(result.Exceptions, x => Assert.Contains("excluded from output VAT", x));
    }

}
