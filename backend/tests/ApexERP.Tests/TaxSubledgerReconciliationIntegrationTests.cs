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
        await context.SaveChangesAsync();

        var orphanedSource = await reconciliation.RunAsync(
            companyId, "Tax", invoiceDate.AddDays(2), Guid.NewGuid());
        Assert.Equal("Unreconciled", orphanedSource.Status);
        Assert.Contains("exact same-company source invoice", orphanedSource.Explanation);
    }
}
