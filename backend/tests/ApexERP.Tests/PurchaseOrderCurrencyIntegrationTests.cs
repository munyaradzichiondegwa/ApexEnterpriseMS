using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class PurchaseOrderCurrencyIntegrationTests
{
    private static async Task<(Guid CompanyId, Guid SupplierId, Guid PurchaseOrderId)> SeedAsync(
        TestDb db, string? purchaseOrderCurrency)
    {
        var companyId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid();
        await using var seed = db.NewContext(companyId);
        seed.Companies.Add(new Company
        {
            Id = companyId, Name = "PO currency AP test",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.Vendors.Add(new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "PO-CUR-V",
            Name = "PO Currency Vendor", Currency = "USD", IsApproved = true,
            TaxClearanceValidTo = new DateTime(2027, 12, 31), RegistrationValidTo = new DateTime(2027, 12, 31)
        });
        seed.Suppliers.Add(new Supplier
        {
            Id = supplierId, CompanyId = companyId, Code = "PO-CUR-S",
            Name = "PO Currency Supplier", Currency = "USD",
            ProcurementVendorId = vendorId, ProcurementVendorLinkedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            ProcurementVendorLinkedBy = Guid.NewGuid(),
            ProcurementVendorLinkReason = "Seeded fixture confirms both records are the same legal counterparty.",
            ProcurementVendorLinkEvidenceReference = "TEST-KYC-PO-CUR-001"
        });
        seed.PurchaseOrders.Add(new PurchaseOrder
        {
            Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
            PoNo = "PO-CUR-001", IssueDate = new DateTime(2026, 12, 1),
            Status = PurchaseOrderStatus.Approved, Total = 100m,
            Currency = purchaseOrderCurrency
        });
        await seed.SaveChangesAsync();
        return (companyId, supplierId, purchaseOrderId);
    }

    private static ApService CreateService(ApexERP.Infrastructure.Data.ApexErpDbContext db)
    {
        var audit = new AuditService(db);
        var gl = new GlPostingService(db, audit, new JournalControlOptions());
        return new ApService(db, gl);
    }

    [PostgresFact]
    public async Task Database_rejects_changes_to_a_recorded_purchase_order_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var po = await ctx.PurchaseOrders.SingleAsync(x => x.Id == seeded.PurchaseOrderId);
        po.Currency = "ZWL";

        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task Legacy_purchase_order_currency_can_be_reconciled_once_then_becomes_immutable()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, null);
        await using (var reconcile = db.NewContext(seeded.CompanyId))
        {
            var po = await reconcile.PurchaseOrders.SingleAsync(x => x.Id == seeded.PurchaseOrderId);
            po.Currency = "USD";
            await reconcile.SaveChangesAsync();
        }

        await using var verify = db.NewContext(seeded.CompanyId);
        var reconciled = await verify.PurchaseOrders.SingleAsync(x => x.Id == seeded.PurchaseOrderId);
        Assert.Equal("USD", reconciled.Currency);
        reconciled.Currency = "ZWL";
        await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_a_PO_vendor_without_an_explicit_supplier_crosswalk()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var unmappedSupplierId = Guid.NewGuid();
        ctx.Suppliers.Add(new Supplier
        {
            Id = unmappedSupplierId, CompanyId = seeded.CompanyId,
            Code = "PO-CUR-UNMAPPED", Name = "Unmapped AP supplier", Currency = "USD"
        });
        await ctx.SaveChangesAsync();
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, unmappedSupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                Array.Empty<ApInvoiceLineRequest>(), purchaseOrderId: seeded.PurchaseOrderId));

        Assert.Contains("explicit", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("crosswalk", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_currency_that_differs_from_the_linked_purchase_order()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "ZWL", 1m,
                Array.Empty<ApInvoiceLineRequest>(), purchaseOrderId: seeded.PurchaseOrderId));

        Assert.Contains("must match the immutable purchase-order currency", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_a_legacy_purchase_order_with_unreconciled_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, null);
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                Array.Empty<ApInvoiceLineRequest>(), purchaseOrderId: seeded.PurchaseOrderId));

        Assert.Contains("no verified currency", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task Database_rejects_invalid_purchase_order_currency_on_insert()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        await using var ctx = db.NewContext(companyId);
        ctx.Companies.Add(new Company
        {
            Id = companyId, Name = "PO currency constraint test",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        ctx.Vendors.Add(new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "PO-CHECK-V",
            Name = "Currency Constraint Vendor", Currency = "USD"
        });
        ctx.PurchaseOrders.Add(new PurchaseOrder
        {
            CompanyId = companyId, VendorId = vendorId, PoNo = "PO-CHECK-001",
            IssueDate = new DateTime(2026, 12, 2), Status = PurchaseOrderStatus.Draft,
            Total = 25m, Currency = "US"
        });

        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
    }
    [PostgresFact]
    public async Task AP_capture_rejects_an_invalid_currency_code()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "US$", 1m,
                Array.Empty<ApInvoiceLineRequest>()));

        Assert.Contains("three-letter ISO currency", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_a_zero_or_negative_exchange_rate()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 0m,
                Array.Empty<ApInvoiceLineRequest>()));

        Assert.Contains("greater than zero", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_an_empty_invoice()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                Array.Empty<ApInvoiceLineRequest>()));

        Assert.Contains("must contain at least one line", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_negative_invoice_line_values()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var service = CreateService(ctx);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                new[] { new ApInvoiceLineRequest("Invalid expense", -1m, 100m, null, Guid.NewGuid()) }));

        Assert.Contains("positive quantity", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_an_inactive_supplier()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var supplier = await ctx.Suppliers.SingleAsync(x => x.Id == seeded.SupplierId);
        supplier.IsActive = false;
        await ctx.SaveChangesAsync();

        var service = CreateService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                new[] { new ApInvoiceLineRequest("Expense", 1m, 100m, null, Guid.NewGuid()) }));

        Assert.Contains("inactive supplier", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_capture_rejects_an_invalid_supplier_withholding_rate()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedAsync(db, "USD");
        await using var ctx = db.NewContext(seeded.CompanyId);
        var supplier = await ctx.Suppliers.SingleAsync(x => x.Id == seeded.SupplierId);
        supplier.WhtApplicable = true;
        supplier.WhtRate = 1.5m;
        await ctx.SaveChangesAsync();

        var service = CreateService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(seeded.CompanyId, seeded.SupplierId,
                new DateTime(2026, 12, 2), "USD", 1m,
                new[] { new ApInvoiceLineRequest("Expense", 1m, 100m, null, Guid.NewGuid()) }));

        Assert.Contains("withholding-tax rate must be between zero and one", error.Message);
        Assert.Empty(await ctx.ApInvoices.ToListAsync());
    }

}
