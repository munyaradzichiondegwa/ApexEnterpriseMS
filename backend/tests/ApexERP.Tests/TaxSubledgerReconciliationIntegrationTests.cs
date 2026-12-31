using Microsoft.EntityFrameworkCore;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class TaxSubledgerReconciliationIntegrationTests
{
    [PostgresFact]
    public async Task Tax_bridge_matches_exact_invoice_tax_journal_lines_and_surfaces_unlinked_control_movements()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();
        var revenue = new GlAccount
        {
            CompanyId = companyId, Code = "4000", Name = "Service revenue",
            Type = GlAccountType.Income, Currency = "USD"
        };
        var arControl = new GlAccount
        {
            CompanyId = companyId, Code = "1100", Name = "Trade receivables",
            Type = GlAccountType.Asset, Currency = "USD"
        };
        var vatOutput = new GlAccount
        {
            CompanyId = companyId, Code = "2100", Name = "VAT output control",
            Type = GlAccountType.Liability, Currency = "USD"
        };
        var taxCode = new TaxCode
        {
            Id = taxCodeId, CompanyId = companyId, Code = "VAT15", Name = "VAT 15%",
            Rate = 0.15m, Type = TaxType.VAT, IsActive = true,
            EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var mapping = new TaxAccountMapping
        {
            CompanyId = companyId, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT",
            TaxCodeId = taxCodeId, GlAccountId = vatOutput.Id, VersionNumber = 1,
            EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = TaxConfigurationStatus.Approved,
            SubmittedBy = Guid.NewGuid(), SubmittedAt = new DateTime(2026, 1, 1),
            ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1)
        };

        await using var context = db.NewContext(companyId);
        context.GlAccounts.AddRange(revenue, arControl, vatOutput);
        context.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = companyId, Code = "TAX-BRIDGE-01", Name = "Tax bridge customer"
        });
        context.TaxCodes.Add(taxCode);
        context.TaxAccountMappings.Add(mapping);
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var ar = new ArService(context, gl);
        var invoiceDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var invoice = await ar.CreateInvoiceAsync(companyId, customerId, invoiceDate, "USD", 1m,
            new[] { new ArInvoiceLineRequest("Taxable service", 1m, 100m, taxCodeId, revenue.Id) },
            vatOutput.Id);
        await ar.PostInvoiceAsync(companyId, invoice.Id, arControl.Id, vatOutput.Id);

        var reconciliation = new ReconciliationService(context, gl, null!, null!, audit);
        var matched = await reconciliation.RunAsync(companyId, "Tax", invoiceDate, Guid.NewGuid());
        Assert.Equal("Reconciled", matched.Status);
        Assert.Equal(15m, matched.SubledgerTotal);
        Assert.Equal(15m, matched.GlTotal);
        Assert.Equal(0m, matched.Difference);

        // A reversed invoice's immutable source components must be neutralised with its
        // original posted journal. The compensating journal has no duplicate component rows.
        var reversal = await gl.ReverseAsync(companyId, invoice.JournalEntryId!.Value,
            invoiceDate.AddDays(2), "Tax subledger reversal acceptance.");
        Assert.Equal(invoice.JournalEntryId.Value, reversal.ReversalOfId);
        var afterReversal = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(2), Guid.NewGuid());
        Assert.Equal("Reconciled", afterReversal.Status);
        Assert.Equal(0m, afterReversal.SubledgerTotal);
        Assert.Equal(0m, afterReversal.GlTotal);
        Assert.Equal(0m, afterReversal.Difference);
        await gl.PostAsync(companyId, invoiceDate.AddDays(1), JournalSource.Manual,
            "Unlinked VAT control-account adjustment", "TAX-BRIDGE-ADJUSTMENT",
            new[]
            {
                new GlLineRequest(revenue.Id, 2m, 0m, "USD", 1m),
                new GlLineRequest(vatOutput.Id, 0m, 2m, "USD", 1m)
            }, postedBy: Guid.NewGuid());

        var withUnlinkedMovement = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(1), Guid.NewGuid());
        Assert.Equal("Unreconciled", withUnlinkedMovement.Status);
        Assert.Equal(15m, withUnlinkedMovement.SubledgerTotal);
        Assert.Equal(17m, withUnlinkedMovement.GlTotal);
        Assert.Equal(-2m, withUnlinkedMovement.Difference);
        Assert.Contains("Unlinked or manual control-account movements", withUnlinkedMovement.Explanation);

        var sourceComponent = await context.InvoiceTaxComponents.AsNoTracking()
            .FirstAsync(x => x.CompanyId == companyId && x.InvoiceKind == "AR" && x.InvoiceId == invoice.Id);
        context.InvoiceTaxComponents.Add(new InvoiceTaxComponent
        {
            CompanyId = companyId, InvoiceKind = "AR", InvoiceId = Guid.NewGuid(),
            TaxCodeId = sourceComponent.TaxCodeId, TaxType = sourceComponent.TaxType,
            TaxableBase = sourceComponent.TaxableBase, Rate = sourceComponent.Rate,
            InvoiceLineId = sourceComponent.InvoiceLineId,
            Amount = sourceComponent.Amount, GlAccountId = sourceComponent.GlAccountId,
            TaxAccountMappingId = sourceComponent.TaxAccountMappingId,
            MappingVersionNumber = sourceComponent.MappingVersionNumber,
            JournalEntryId = sourceComponent.JournalEntryId, JournalLineId = sourceComponent.JournalLineId
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());

    }

    [PostgresFact]
    public async Task Tax_bridge_reconciles_AR_credit_note_VAT_and_preserves_manual_offset_and_reversal_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var originalJournalId = Guid.NewGuid();
        var creditNoteJournalId = Guid.NewGuid();
        var offsetJournalId = Guid.NewGuid();
        var originalVatLineId = Guid.NewGuid();
        var invoiceLineId = Guid.NewGuid();
        var revenue = new GlAccount { CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD" };
        var arControl = new GlAccount { CompanyId = companyId, Code = "1100", Name = "AR control", Type = GlAccountType.Asset, Currency = "USD" };
        var vatOutput = new GlAccount { CompanyId = companyId, Code = "2100", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD" };
        var taxCode = new TaxCode
        {
            Id = taxCodeId, CompanyId = companyId, Code = "VAT15", Name = "VAT 15%",
            Rate = 0.15m, Type = TaxType.VAT, IsActive = true, EffectiveFrom = new DateTime(2026, 1, 1)
        };
        var mapping = new TaxAccountMapping
        {
            CompanyId = companyId, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT",
            TaxCodeId = taxCodeId, GlAccountId = vatOutput.Id, VersionNumber = 1,
            EffectiveFrom = new DateTime(2026, 1, 1), Status = TaxConfigurationStatus.Approved,
            SubmittedBy = Guid.NewGuid(), SubmittedAt = new DateTime(2026, 1, 1),
            ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1)
        };
        var invoiceDate = new DateTime(2026, 1, 15);

        await using var context = db.NewContext(companyId);
        context.GlAccounts.AddRange(revenue, arControl, vatOutput);
        context.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = companyId, Code = "CREDIT-TAX-01", Name = "Credit tax customer"
        });
        context.TaxCodes.Add(taxCode);
        context.TaxAccountMappings.Add(mapping);
        context.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
            StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31)
        });
        var invoice = new ArInvoice
        {
            Id = invoiceId, CompanyId = companyId, CustomerId = customerId,
            InvoiceNo = "AR-CREDIT-TAX-001", InvoiceDate = invoiceDate,
            DueDate = invoiceDate.AddDays(30), Currency = "USD", ExchangeRate = 1m,
            Subtotal = 100m, VatAmount = 15m, Total = 115m, Outstanding = 115m,
            Status = InvoiceStatus.Posted, JournalEntryId = originalJournalId,
            VatOutputAccountId = vatOutput.Id
        };
        context.ArInvoices.Add(invoice);
        context.ArInvoiceLines.Add(new ArInvoiceLine
        {
            Id = invoiceLineId, ArInvoiceId = invoiceId, Description = "Taxable consulting service",
            Quantity = 1m, UnitPrice = 100m, TaxCodeId = taxCodeId, LineSubtotal = 100m,
            LineVat = 15m, LineTotal = 115m, GlAccountId = revenue.Id
        });
        context.JournalEntries.AddRange(
            new JournalEntry
            {
                Id = originalJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CREDIT-TAX-001", Reference = invoice.InvoiceNo,
                EntryDate = invoiceDate, Source = JournalSource.AR, Status = JournalStatus.Posted
            },
            new JournalEntry
            {
                Id = creditNoteJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CREDIT-TAX-CN-001", Reference = "CN-CREDIT-TAX-001",
                EntryDate = invoiceDate.AddDays(1), Source = JournalSource.AR, Status = JournalStatus.Posted
            },
            new JournalEntry
            {
                Id = offsetJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AR-CREDIT-TAX-OFFSET", Reference = "MANUAL-TAX-OFFSET",
                EntryDate = invoiceDate.AddDays(1), Source = JournalSource.Manual, Status = JournalStatus.Posted
            });
        context.JournalLines.AddRange(
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = originalJournalId, GlAccountId = arControl.Id, Debit = 115m, BaseDebit = 115m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = originalJournalId, GlAccountId = revenue.Id, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = originalVatLineId, JournalEntryId = originalJournalId, GlAccountId = vatOutput.Id, Credit = 15m, BaseCredit = 15m, Currency = "USD", ExchangeRate = 1m, TaxCodeId = taxCodeId },
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = creditNoteJournalId, GlAccountId = revenue.Id, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = creditNoteJournalId, GlAccountId = vatOutput.Id, Debit = 3m, BaseDebit = 3m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = creditNoteJournalId, GlAccountId = arControl.Id, Credit = 23m, BaseCredit = 23m, Currency = "USD", ExchangeRate = 1m },
            // This unrelated credit masks the credit note's debit in the control account.
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = offsetJournalId, GlAccountId = revenue.Id, Debit = 3m, BaseDebit = 3m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = Guid.NewGuid(), JournalEntryId = offsetJournalId, GlAccountId = vatOutput.Id, Credit = 3m, BaseCredit = 3m, Currency = "USD", ExchangeRate = 1m });
        context.InvoiceTaxComponents.Add(new InvoiceTaxComponent
        {
            CompanyId = companyId, InvoiceKind = "AR", InvoiceId = invoiceId, InvoiceLineId = invoiceLineId,
            TaxCodeId = taxCodeId, TaxType = TaxType.VAT, TaxableBase = 100m, Rate = 0.15m, Amount = 15m,
            GlAccountId = vatOutput.Id, TaxAccountMappingId = mapping.Id, MappingVersionNumber = 1,
            JournalEntryId = originalJournalId, JournalLineId = originalVatLineId
        });
        context.ArCreditNotes.Add(new ArCreditNote
        {
            CompanyId = companyId, CreditNoteNo = "CN-CREDIT-TAX-001", ArInvoiceId = invoiceId,
            CustomerId = customerId, Amount = 23m, Reason = "Posted VAT-bearing credit note",
            Status = "Posted", RevenueReversalAccountId = revenue.Id,
            ArControlAccountId = arControl.Id, VatOutputAccountId = vatOutput.Id,
            JournalEntryId = creditNoteJournalId
        });
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var reconciliation = new ReconciliationService(context, gl, null!, null!, audit);
        var run = await reconciliation.RunAsync(companyId, "Tax", invoiceDate.AddDays(2), Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Equal(12m, run.SubledgerTotal);
        Assert.Equal(15m, run.GlTotal);
        Assert.Equal(-3m, run.Difference);
        Assert.Contains("Unlinked or manual control-account movements", run.Explanation);
        Assert.DoesNotContain("CN-CREDIT-TAX-001", run.Explanation);

        // Reverse the unrelated manual offset through the immutable ledger lifecycle.
        // Its later reversal must not rewrite the historical balance before the reversal date.
        var offsetReversal = await gl.ReverseAsync(companyId, offsetJournalId,
            invoiceDate.AddDays(3), "Reverse the unrelated manual VAT-control offset.");
        Assert.Equal(offsetJournalId, offsetReversal.ReversalOfId);
        var matchedCreditNote = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(3), Guid.NewGuid());
        Assert.Equal("Reconciled", matchedCreditNote.Status);
        Assert.Equal(12m, matchedCreditNote.SubledgerTotal);
        Assert.Equal(12m, matchedCreditNote.GlTotal);
        Assert.Equal(0m, matchedCreditNote.Difference);

        // The credit-note effect remains in a historical balance before its exact reversal,
        // then returns to the original invoice VAT liability from the reversal's effective date.
        var taxCompliance = new TaxComplianceService(context);
        var vatBeforeCreditReversal = await taxCompliance.GenerateVatReturnAsync(
            companyId, invoiceDate, invoiceDate.AddDays(20));
        Assert.Equal(12m, vatBeforeCreditReversal.OutputVat);
        Assert.Empty(vatBeforeCreditReversal.Exceptions);

        var creditNoteReversal = await gl.ReverseAsync(companyId, creditNoteJournalId,
            invoiceDate.AddDays(4), "Reverse the posted credit note for lifecycle acceptance.");
        Assert.Equal(creditNoteJournalId, creditNoteReversal.ReversalOfId);
        var beforeCreditNoteReversal = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(3), Guid.NewGuid());
        Assert.Equal("Reconciled", beforeCreditNoteReversal.Status);
        Assert.Equal(12m, beforeCreditNoteReversal.SubledgerTotal);
        var afterCreditNoteReversal = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(4), Guid.NewGuid());
        Assert.Equal("Reconciled", afterCreditNoteReversal.Status);
        Assert.Equal(15m, afterCreditNoteReversal.SubledgerTotal);
        Assert.Equal(15m, afterCreditNoteReversal.GlTotal);
        Assert.Equal(0m, afterCreditNoteReversal.Difference);
        var vatAfterCreditReversal = await taxCompliance.GenerateVatReturnAsync(
            companyId, invoiceDate, invoiceDate.AddDays(20));
        Assert.Equal(15m, vatAfterCreditReversal.OutputVat);
        Assert.Empty(vatAfterCreditReversal.Exceptions);

        // A direct GL reversal without the AR subledger pointer must still be found in
        // the reversal period, even though the original invoice date is in an earlier period.
        var ar = new ArService(context, gl);
        var unlinkedInvoice = await ar.CreateInvoiceAsync(companyId, customerId, invoiceDate,
            "USD", 1m,
            new[] { new ArInvoiceLineRequest("Unlinked reversal evidence", 1m, 100m, taxCodeId, revenue.Id) },
            vatOutput.Id);
        await ar.PostInvoiceAsync(companyId, unlinkedInvoice.Id, arControl.Id, vatOutput.Id);
        var unlinkedReversalDate = new DateTime(2026, 2, 5, 0, 0, 0, DateTimeKind.Utc);
        await gl.ReverseAsync(companyId, unlinkedInvoice.JournalEntryId!.Value,
            unlinkedReversalDate, "Create an intentionally unlinked AR reversal for tax-period acceptance.");

        var reversalPeriodReturn = await taxCompliance.GenerateVatReturnAsync(
            companyId, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0m, reversalPeriodReturn.OutputVat);
        Assert.Contains(reversalPeriodReturn.Exceptions,
            exception => exception.Contains(unlinkedInvoice.InvoiceNo, StringComparison.Ordinal));
    }

}
