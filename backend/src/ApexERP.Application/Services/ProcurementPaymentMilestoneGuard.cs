using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

/// <summary>
/// Payment-release gate for purchase orders governed by a procurement contract payment schedule.
/// Legacy purchase orders without a recorded milestone schedule retain the existing AP workflow.
/// </summary>
public static class ProcurementPaymentMilestoneGuard
{
    public static async Task EnsureInvoiceCertifiedAsync(
        ApexErpDbContext db, Guid companyId, Guid purchaseOrderId, Guid invoiceId,
        decimal invoiceTotal, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || purchaseOrderId == Guid.Empty || invoiceId == Guid.Empty || invoiceTotal <= 0m)
            throw new InvalidOperationException("A company, purchase order, posted invoice and positive invoice total are required for milestone payment validation.");

        var links = await db.ProcurementLifecycleEvents.AsNoTracking()
            .Where(x => x.CompanyId == companyId &&
                x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
            .Select(x => new { x.TenderNoticeId, x.PayloadJson })
            .ToListAsync(ct);
        var linkedTenders = links
            .Where(x => ReadGuid(x.PayloadJson, "purchaseOrderId") == purchaseOrderId)
            .Select(x => x.TenderNoticeId)
            .Distinct()
            .ToList();
        if (linkedTenders.Count == 0)
            return;

        var scheduledTenders = await db.ProcurementLifecycleEvents.AsNoTracking()
            .Where(x => x.CompanyId == companyId && linkedTenders.Contains(x.TenderNoticeId) &&
                x.EventType == "ProcurementPaymentMilestoneProposed")
            .Select(x => x.TenderNoticeId)
            .Distinct()
            .ToListAsync(ct);
        if (scheduledTenders.Count == 0)
            return;

        if (scheduledTenders.Count > 1)
            throw new InvalidOperationException("The purchase order is linked to multiple tenders with payment schedules; payment release is blocked pending contract-link reconciliation.");

        var tenderId = scheduledTenders[0];
        var certificationPayloads = await db.ProcurementLifecycleEvents.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.TenderNoticeId == tenderId &&
                x.EventType == "ProcurementPaymentMilestoneCertified")
            .Select(x => x.PayloadJson)
            .ToListAsync(ct);

        var certifiedAmount = 0m;
        foreach (var json in certificationPayloads)
        {
            if (ReadGuid(json, "apInvoiceId") != invoiceId)
                continue;
            certifiedAmount += ReadDecimal(json, "invoiceAmount");
        }

        if (certifiedAmount < invoiceTotal)
            throw new InvalidOperationException(
                $"Payment is blocked: AP invoice {invoiceId} is not fully certified against an approved contract payment milestone. Certified: {certifiedAmount:0.00}; invoice total: {invoiceTotal:0.00}.");
        if (certifiedAmount > invoiceTotal)
            throw new InvalidOperationException("Payment is blocked: recorded milestone certification exceeds the current AP invoice total. Reconcile the invoice and certification evidence.");
    }

    private static Guid ReadGuid(string json, string propertyName)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                property.Value.ValueKind == JsonValueKind.String &&
                Guid.TryParse(property.Value.GetString(), out var value))
                return value;
        }
        return Guid.Empty;
    }

    private static decimal ReadDecimal(string json, string propertyName)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetDecimal(out var value))
                return value;
        }
        return 0m;
    }
}
