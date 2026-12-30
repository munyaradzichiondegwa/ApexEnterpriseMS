using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class SupplyChainIntegrationTests
{
    [PostgresFact]
    public async Task Supplier_vendor_crosswalk_is_company_scoped_unique_evidenced_and_immutable()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var vendorA = Guid.NewGuid();
        var vendorC = Guid.NewGuid();
        var vendorB = Guid.NewGuid();
        var supplierA = Guid.NewGuid();
        var supplierA2 = Guid.NewGuid();
        await using (var seed = db.NewContext(companyA))
        {
            seed.Companies.Add(new Company { Id = companyA, Name = "Crosswalk A", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Vendors.AddRange(
                new Vendor { Id = vendorA, CompanyId = companyA, Code = "V-A", Name = "Vendor A" },
                new Vendor { Id = vendorC, CompanyId = companyA, Code = "V-C", Name = "Vendor C" });
            seed.Suppliers.AddRange(
                new Supplier { Id = supplierA, CompanyId = companyA, Code = "S-A", Name = "Supplier A" },
                new Supplier { Id = supplierA2, CompanyId = companyA, Code = "S-A2", Name = "Supplier A2" });
            await seed.SaveChangesAsync();
        }
        await using (var otherCompany = db.NewContext(companyB))
        {
            otherCompany.Companies.Add(new Company { Id = companyB, Name = "Crosswalk B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            otherCompany.Vendors.Add(new Vendor { Id = vendorB, CompanyId = companyB, Code = "V-B", Name = "Vendor B" });
            await otherCompany.SaveChangesAsync();
        }

        await using (var crossCompany = db.NewContext(companyA))
        {
            var supplier = await crossCompany.Suppliers.SingleAsync(x => x.Id == supplierA);
            supplier.ProcurementVendorId = vendorB;
            supplier.ProcurementVendorLinkedAtUtc = DateTime.UtcNow;
            supplier.ProcurementVendorLinkedBy = Guid.NewGuid();
            supplier.ProcurementVendorLinkReason = "Verified against the legal counterparty register.";
            supplier.ProcurementVendorLinkEvidenceReference = "KYC-2026-001";
            await Assert.ThrowsAsync<DbUpdateException>(() => crossCompany.SaveChangesAsync());
        }

        var linkedAt = DateTime.UtcNow;
        var linkedBy = Guid.NewGuid();
        await using (var valid = db.NewContext(companyA))
        {
            var supplier = await valid.Suppliers.SingleAsync(x => x.Id == supplierA);
            supplier.ProcurementVendorId = vendorA;
            supplier.ProcurementVendorLinkedAtUtc = linkedAt;
            supplier.ProcurementVendorLinkedBy = linkedBy;
            supplier.ProcurementVendorLinkReason = "Verified against the legal counterparty register.";
            supplier.ProcurementVendorLinkEvidenceReference = "KYC-2026-001";
            await valid.SaveChangesAsync();
        }

        await using (var immutable = db.NewContext(companyA))
        {
            var supplier = await immutable.Suppliers.SingleAsync(x => x.Id == supplierA);
            supplier.ProcurementVendorId = vendorC;
            await Assert.ThrowsAsync<DbUpdateException>(() => immutable.SaveChangesAsync());
        }

        await using (var incomplete = db.NewContext(companyA))
        {
            var supplier = await incomplete.Suppliers.SingleAsync(x => x.Id == supplierA2);
            supplier.ProcurementVendorId = vendorC;
            await Assert.ThrowsAsync<DbUpdateException>(() => incomplete.SaveChangesAsync());
        }

        await using (var duplicate = db.NewContext(companyA))
        {
            var supplier = await duplicate.Suppliers.SingleAsync(x => x.Id == supplierA2);
            supplier.ProcurementVendorId = vendorA;
            supplier.ProcurementVendorLinkedAtUtc = DateTime.UtcNow;
            supplier.ProcurementVendorLinkedBy = Guid.NewGuid();
            supplier.ProcurementVendorLinkReason = "Verified as a second supplier record for the same legal entity.";
            supplier.ProcurementVendorLinkEvidenceReference = "KYC-2026-002";
            await Assert.ThrowsAsync<DbUpdateException>(() => duplicate.SaveChangesAsync());
        }

        await using (var unlink = db.NewContext(companyA))
        {
            var supplier = await unlink.Suppliers.SingleAsync(x => x.Id == supplierA);
            supplier.ProcurementVendorId = null;
            supplier.ProcurementVendorLinkedAtUtc = null;
            supplier.ProcurementVendorLinkedBy = null;
            supplier.ProcurementVendorLinkReason = null;
            supplier.ProcurementVendorLinkEvidenceReference = null;
            await Assert.ThrowsAsync<DbUpdateException>(() => unlink.SaveChangesAsync());
        }

        await using var verify = db.NewContext(companyA);
        var persisted = await verify.Suppliers.SingleAsync(x => x.Id == supplierA);
        Assert.Equal(vendorA, persisted.ProcurementVendorId);
        Assert.Equal(linkedAt.Ticks / 10, persisted.ProcurementVendorLinkedAtUtc!.Value.Ticks / 10);
        Assert.Equal(linkedBy, persisted.ProcurementVendorLinkedBy);
    }

    [PostgresFact]
    public async Task Goods_receipt_rejects_an_empty_receipt_before_mutating_the_database()
    {
        await using var db = await TestDb.CreateAsync();
        await using var ctx = db.NewContext(Guid.NewGuid());
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new SupplyChainService(ctx, new InventoryService(ctx, gl));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.ReceiveGoodsAsync(Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 3, 1),
                null, Array.Empty<GrnLineRequest>()));

        Assert.Empty(await ctx.GoodsReceipts.ToListAsync());
        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
    }
    [PostgresFact]
    public async Task Goods_receipt_rejects_an_inventory_item_that_differs_from_the_po_line()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var poId = Guid.NewGuid();
        var poLineId = Guid.NewGuid();
        var orderedItemId = Guid.NewGuid();
        var wrongItemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "GRN control test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "GRN-V1", Name = "GRN Test Vendor",
                IsApproved = true, TaxClearanceValidTo = new DateTime(2027, 12, 31),
                RegistrationValidTo = new DateTime(2027, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = assetAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD"
                },
                new GlAccount
                {
                    Id = cogsAccountId, CompanyId = companyId, Code = "5100",
                    Name = "Cost of Sales", Type = GlAccountType.Expense, Currency = "USD"
                });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = orderedItemId, CompanyId = companyId, Sku = "ORDERED-ITEM",
                Name = "Ordered item", AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId
            });
            seed.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-GRN-ITEM",
                IssueDate = new DateTime(2026, 3, 1), Status = PurchaseOrderStatus.Approved,
                Total = 100m, Currency = "USD",
                Lines = new List<PurchaseOrderLine>
                {
                    new()
                    {
                        Id = poLineId, InventoryItemId = orderedItemId,
                        QuantityOrdered = 10m, QuantityReceived = 0m, UnitCost = 10m, LineTotal = 100m
                    }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var service = new SupplyChainService(ctx,
            new InventoryService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions())));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReceiveGoodsAsync(companyId, poId, new DateTime(2026, 3, 2), null,
                new[] { new GrnLineRequest(poLineId, wrongItemId, 1m, 10m) }));
        Assert.Contains("does not match the purchase order line", error.Message);

        var unchangedPo = await ctx.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == poId);
        Assert.Equal(0m, unchangedPo.Lines.Single().QuantityReceived);
        Assert.Empty(await ctx.GoodsReceipts.ToListAsync());
        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
    }

    [PostgresFact]
    public async Task Project_tagged_purchase_order_and_goods_receipt_preserve_project_on_inventory_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var roleId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var projectId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "project-procurement-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager"
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-PROC-01",
                Name = "Project procurement test", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), Budget = 1000m, Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        Guid purchaseOrderId;
        Guid purchaseOrderLineId;
        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            var po = await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 2m, 25m) },
                ct: default, projectId: projectId);
            Assert.Equal(projectId, po.ProjectId);
            await service.ApproveAsync(companyId, po.Id, Guid.NewGuid());
            purchaseOrderId = po.Id;
            purchaseOrderLineId = po.Lines.Single().Id;
            await service.ReceiveGoodsAsync(companyId, po.Id, new DateTime(2026, 12, 2), null,
                new[] { new GrnLineRequest(purchaseOrderLineId, seeded.ItemId, 2m, 25m) });
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedPo = await verify.PurchaseOrders.SingleAsync(x => x.Id == purchaseOrderId);
        Assert.Equal(projectId, persistedPo.ProjectId);
        var journal = await verify.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(2, journal.Lines.Count);
        Assert.All(journal.Lines, line => Assert.Equal(projectId, line.ProjectId));
    }

    [PostgresFact]
    public async Task Purchase_order_currency_is_snapshotted_and_does_not_follow_later_vendor_master_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        PurchaseOrder po;
        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            po = await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 2m, 25m) });
            var vendor = await ctx.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
            vendor.Currency = "ZWL";
            await ctx.SaveChangesAsync();
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persisted = await verify.PurchaseOrders.SingleAsync(x => x.Id == po.Id);
        Assert.Equal("USD", persisted.Currency);
        Assert.Equal("ZWL", (await verify.Vendors.SingleAsync(x => x.Id == seeded.VendorId)).Currency);
    }

    [PostgresFact]
    public async Task Purchase_order_creation_rejects_an_invalid_vendor_currency_code()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
        var vendor = await ctx.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
        vendor.Currency = "US DOLLAR";
        await ctx.SaveChangesAsync();

        var service = CreateSupplyChainService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 1m, 10m) }));
        Assert.Contains("valid three-letter ISO currency", error.Message);
        Assert.Empty(await ctx.PurchaseOrders.ToListAsync());
    }

    [PostgresFact]
    public async Task Public_sector_fund_centre_purchase_order_rejects_foreign_currency_before_creation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
        var company = await ctx.Companies.SingleAsync(x => x.Id == companyId);
        company.IsPublicSectorEntity = true;
        company.FunctionalCurrency = "ZWL";
        await ctx.SaveChangesAsync();

        var service = CreateSupplyChainService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 1m, 10m) },
                fundCentreId: Guid.NewGuid()));
        Assert.Contains("company's functional currency", error.Message);
        Assert.Empty(await ctx.PurchaseOrders.ToListAsync());
    }

    [PostgresFact]
    public async Task Supplier_return_posts_exact_GRN_FIFO_reversal_and_reduces_net_PO_receipt()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        GoodsReceipt receipt;
        SupplierReturn supplierReturn;
        var receiptDate = new DateTime(2026, 11, 28);

        Guid quarantinedLotId;
        var quarantineActor = Guid.NewGuid();
        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var item = await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
            item.RequiresLotTracking = true;
            await ctx.SaveChangesAsync();
            var service = CreateSupplyChainService(ctx);
            receipt = await service.ReceiveGoodsAsync(companyId, po.Id, receiptDate, null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 10m, 5m, "LOT-DAMAGED") });
            Assert.NotNull(receipt.Lines.Single().InventoryMovementId);
            var sourceReceiptLine = await ctx.GoodsReceiptLines.SingleAsync(x =>
                x.Id == receipt.Lines.Single().Id);
            var sourceMovementId = sourceReceiptLine.InventoryMovementId;
            sourceReceiptLine.InventoryMovementId = null;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateSupplierReturnAsync(companyId, receipt.Id, new DateTime(2026, 11, 29),
                    "Reject return without posted GRN journal evidence",
                    new[] { new SupplierReturnLineRequest(receipt.Lines.Single().Id, 1m) }, Guid.NewGuid()));
            sourceReceiptLine.InventoryMovementId = sourceMovementId;
            await ctx.SaveChangesAsync();
            var sourceMovement = await ctx.InventoryMovements.SingleAsync(x => x.Id == sourceMovementId!.Value);
            var sourceWarehouseId = sourceMovement.WarehouseId;
            sourceMovement.WarehouseId = Guid.NewGuid();
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateSupplierReturnAsync(companyId, receipt.Id, new DateTime(2026, 11, 29),
                    "Reject return when GRN movement warehouse no longer matches its receipt",
                    new[] { new SupplierReturnLineRequest(receipt.Lines.Single().Id, 1m) }, Guid.NewGuid()));
            sourceMovement.WarehouseId = sourceWarehouseId;
            await ctx.SaveChangesAsync();
            var lot = await ctx.InventoryLotBalances.SingleAsync(x =>
                x.CompanyId == companyId && x.InventoryItemId == seeded.ItemId && x.LotNumber == "LOT-DAMAGED");
            quarantinedLotId = lot.Id;
            var inventory = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            await inventory.SetLotQuarantineAsync(companyId, lot.Id, true,
                "Damaged packaging confirmed at receiving inspection", quarantineActor);
            var abandonedPreparer = Guid.NewGuid();
            var abandoned = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 29), "Initial return selection", new[]
                {
                    new SupplierReturnLineRequest(receipt.Lines.Single().Id, 2m)
                }, abandonedPreparer);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CancelSupplierReturnAsync(companyId, abandoned.Id,
                    "Withdraw initial draft", abandonedPreparer));
            var cancelled = await service.CancelSupplierReturnAsync(companyId, abandoned.Id,
                "Inspection scope changed; release reservation", Guid.NewGuid());
            Assert.Equal("Cancelled", cancelled.Status);
            Assert.NotNull(cancelled.CancelledAt);
            Assert.Equal("Inspection scope changed; release reservation", cancelled.CancellationReason);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostSupplierReturnAsync(companyId, abandoned.Id, Guid.NewGuid()));
            // The cancelled 2-unit draft must no longer reserve any of the 10 received units.
            var releasedQuantityProof = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 29), "Verify released return reservation", new[]
                {
                    new SupplierReturnLineRequest(receipt.Lines.Single().Id, 9m)
                }, Guid.NewGuid());
            await service.CancelSupplierReturnAsync(companyId, releasedQuantityProof.Id,
                "Verification draft no longer required", Guid.NewGuid());

            supplierReturn = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 29), "Damaged packaging", new[]
                {
                    new SupplierReturnLineRequest(receipt.Lines.Single().Id, 3m)
                }, Guid.NewGuid());
            Assert.Equal("Draft", supplierReturn.Status);
            var returnSourceReceiptLine = await ctx.GoodsReceiptLines.SingleAsync(x =>
                x.Id == receipt.Lines.Single().Id);
            var returnSourceMovementId = returnSourceReceiptLine.InventoryMovementId;
            returnSourceReceiptLine.InventoryMovementId = null;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostSupplierReturnAsync(companyId, supplierReturn.Id, Guid.NewGuid()));
            returnSourceReceiptLine.InventoryMovementId = returnSourceMovementId;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostSupplierReturnAsync(companyId, supplierReturn.Id, supplierReturn.PreparedBy));
            supplierReturn = await service.PostSupplierReturnAsync(companyId, supplierReturn.Id, Guid.NewGuid());
            Assert.Equal("Posted", supplierReturn.Status);
            var reconciliation = await service.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.True(reconciliation.Reconciled, string.Join(" | ", reconciliation.Exceptions));
            Assert.Equal(35m, reconciliation.GoodsReceivedAmount);
            Assert.Equal(35m, reconciliation.InventoryReceiptJournalAmount);
            var audit = new AuditService(ctx);
            var settings = new SettingsService(ctx);
            var governance = new GovernanceService(ctx, audit, settings);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var sourceToLedger = new ReconciliationService(ctx, gl, governance, settings, audit, supplyChain: service);
            var integrated = await sourceToLedger.RunAsync(companyId, "Procurement", DateTime.UtcNow.Date, Guid.NewGuid());
            Assert.Equal("Reconciled", integrated.Status);
            Assert.Equal(0m, integrated.Difference);
            Assert.Contains("supplier credit-note", integrated.Explanation, StringComparison.OrdinalIgnoreCase);

            // Negative acceptance: detach the GRN movement from its immutable receipt reference.
            // The aggregate must become unreconciled even though the PO and receipt headers remain.
            var grnMovement = await ctx.InventoryMovements.SingleAsync(x =>
                x.MovementType == MovementType.GRN && x.Reference == receipt.GrnNo);
            var originalGrnReference = grnMovement.Reference;
            grnMovement.Reference = receipt.GrnNo + "-TAMPERED";
            await ctx.SaveChangesAsync();
            var blocked = await sourceToLedger.RunAsync(
                companyId, "Procurement", DateTime.UtcNow.Date, Guid.NewGuid());
            Assert.Equal("Unreconciled", blocked.Status);
            Assert.Contains("GRN", blocked.Explanation, StringComparison.OrdinalIgnoreCase);
            grnMovement.Reference = originalGrnReference;
            await ctx.SaveChangesAsync();
            var restored = await sourceToLedger.RunAsync(
                companyId, "Procurement", DateTime.UtcNow.Date, Guid.NewGuid());
            Assert.Equal("Reconciled", restored.Status);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedPo = await verify.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
        Assert.Equal(7m, persistedPo.Lines.Single().QuantityReceived);
        Assert.Equal(PurchaseOrderStatus.Partial, persistedPo.Status);
        Assert.Equal(7m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        var returnLine = await verify.SupplierReturnLines.SingleAsync(x => x.SupplierReturnId == supplierReturn.Id);
        var quarantinedLot = await verify.InventoryLotBalances.SingleAsync(x => x.Id == quarantinedLotId);
        Assert.True(quarantinedLot.IsQuarantined);
        Assert.Equal(7m, quarantinedLot.QuantityOnHand);
        Assert.Equal(new[] { "Quarantined" }, (await verify.InventoryLotQuarantineEvents
            .Where(x => x.CompanyId == companyId && x.InventoryLotBalanceId == quarantinedLotId)
            .Select(x => x.Action).ToListAsync()).ToArray());
        var movement = await verify.InventoryMovements.SingleAsync(x => x.Id == returnLine.InventoryMovementId);
        Assert.Equal(MovementType.SupplierReturn, movement.MovementType);
        Assert.Equal(-3m, movement.Quantity);
        Assert.Equal(5m, movement.UnitCost);
        var journal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == returnLine.JournalEntryId);
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(15m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(15m, journal.Lines.Sum(x => x.Credit));
        Assert.Equal(2, await verify.InventoryMovements.CountAsync(x => x.CompanyId == companyId));
    }


    [PostgresFact]
    public async Task AVCO_supplier_return_posts_GRNI_price_variance_and_reconciles_to_original_GRN_value()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId, ValuationMethod.AVCO);
        var firstPo = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        GoodsReceipt firstReceipt;
        SupplierReturn supplierReturn;

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            firstReceipt = await service.ReceiveGoodsAsync(companyId, firstPo.Id,
                new DateTime(2026, 11, 28), null,
                new[] { new GrnLineRequest(firstPo.Lines.Single().Id, seeded.ItemId, 10m, 5m) });

            var secondPo = await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 11, 27), null,
                new[] { new PoLineRequest(seeded.ItemId, 10m, 7m) });
            secondPo = await service.ApproveAsync(companyId, secondPo.Id, Guid.NewGuid());
            await service.ReceiveGoodsAsync(companyId, secondPo.Id, new DateTime(2026, 11, 29), null,
                new[] { new GrnLineRequest(secondPo.Lines.Single().Id, seeded.ItemId, 10m, 7m) });

            var item = await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
            Assert.Equal(20m, item.QuantityOnHand);
            Assert.Equal(6m, item.AverageCost);

            supplierReturn = await service.CreateSupplierReturnAsync(companyId, firstReceipt.Id,
                new DateTime(2026, 11, 30), "Return at original receipt price", new[]
                {
                    new SupplierReturnLineRequest(firstReceipt.Lines.Single().Id, 3m)
                }, Guid.NewGuid());
            supplierReturn = await service.PostSupplierReturnAsync(companyId, supplierReturn.Id, Guid.NewGuid());

            var reconciliation = await service.GetProcurementLifecycleReconciliationAsync(companyId, firstPo.Id);
            Assert.True(reconciliation.Reconciled, string.Join(" | ", reconciliation.Exceptions));
            Assert.Equal(35m, reconciliation.GoodsReceivedAmount);
            Assert.Equal(35m, reconciliation.InventoryReceiptJournalAmount);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedItem = await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
        Assert.Equal(17m, persistedItem.QuantityOnHand);
        Assert.Equal(6m, persistedItem.AverageCost);
        var returnLine = await verify.SupplierReturnLines.SingleAsync(x => x.SupplierReturnId == supplierReturn.Id);
        Assert.True(returnLine.PriceVarianceJournalEntryId.HasValue);
        var movement = await verify.InventoryMovements.SingleAsync(x => x.Id == returnLine.InventoryMovementId);
        Assert.Equal(-3m, movement.Quantity);
        Assert.Equal(6m, movement.UnitCost);
        var varianceJournal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == returnLine.PriceVarianceJournalEntryId.Value);
        Assert.Equal(JournalStatus.Posted, varianceJournal.Status);
        Assert.Equal(3m, varianceJournal.Lines.Sum(x => x.Debit));
        Assert.Equal(3m, varianceJournal.Lines.Sum(x => x.Credit));
        Assert.Contains(varianceJournal.Lines, x => x.Narrative?.Contains("Unfavourable AVCO supplier-return") == true);
    }

    [PostgresFact]
    public async Task Full_GRN_reversal_returns_all_unbilled_lines_and_reopens_the_PO_for_receipt()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 4m);
        SupplierReturn supplierReturn;

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            var receipt = await service.ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 11, 28), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 4m, 5m) });
            supplierReturn = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 29), "Full receipt reversal", null,
                Guid.NewGuid(), isFullGrnReversal: true);
            Assert.True(supplierReturn.IsFullGrnReversal);
            Assert.Equal(4m, supplierReturn.Lines.Sum(x => x.Quantity));
            supplierReturn = await service.PostSupplierReturnAsync(companyId, supplierReturn.Id, Guid.NewGuid());
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedPo = await verify.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
        Assert.Equal(0m, persistedPo.Lines.Single().QuantityReceived);
        Assert.Equal(PurchaseOrderStatus.Approved, persistedPo.Status);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal("Posted", (await verify.SupplierReturns.SingleAsync(x => x.Id == supplierReturn.Id)).Status);
    }

    [PostgresFact]
    public async Task Supplier_return_reconciles_multiple_GRN_lines_for_the_same_inventory_item()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        Guid returnId;
        Guid receiptId;
        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            var receipt = await service.ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 11, 28), null,
                new[]
                {
                    new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 4m, 5m),
                    new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 6m, 5m)
                });
            var receiptLines = receipt.Lines.ToList();
            Assert.Equal(2, receiptLines.Count);
            Assert.All(receiptLines, x => Assert.NotNull(x.InventoryMovementId));
            receiptId = receipt.Id;

            var supplierReturn = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 29), "Return quantities from both receipt lines",
                new[]
                {
                    new SupplierReturnLineRequest(receiptLines[0].Id, 2m),
                    new SupplierReturnLineRequest(receiptLines[1].Id, 3m)
                }, Guid.NewGuid());
            Assert.Equal(2, supplierReturn.Lines.Count);
            supplierReturn = await service.PostSupplierReturnAsync(
                companyId, supplierReturn.Id, Guid.NewGuid());
            Assert.Equal("Posted", supplierReturn.Status);
            returnId = supplierReturn.Id;

            var reconciliation = await service.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.True(reconciliation.Reconciled, string.Join(" | ", reconciliation.Exceptions));
            Assert.Equal(25m, reconciliation.GoodsReceivedAmount);
            Assert.Equal(25m, reconciliation.InventoryReceiptJournalAmount);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var returnedLines = await verify.SupplierReturnLines
            .Where(x => x.SupplierReturnId == returnId).OrderBy(x => x.Quantity).ToListAsync();
        Assert.Equal(new[] { 2m, 3m }, returnedLines.Select(x => x.Quantity).ToArray());
        Assert.All(returnedLines, x =>
        {
            Assert.NotNull(x.InventoryMovementId);
            Assert.NotNull(x.JournalEntryId);
        });
        var returnMovements = await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.MovementType == MovementType.SupplierReturn).ToListAsync();
        Assert.Equal(2, returnMovements.Count);
        Assert.Equal(-5m, returnMovements.Sum(x => x.Quantity));
        Assert.Equal(5m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal(5m, (await verify.PurchaseOrderLines.SingleAsync(x => x.Id == po.Lines.Single().Id)).QuantityReceived);
        Assert.Equal(2, await verify.SupplierReturnLines.CountAsync(x =>
            x.SupplierReturnId == returnId && x.InventoryMovementId.HasValue));
        Assert.Equal(1, await verify.SupplierReturns.CountAsync(x =>
            x.GoodsReceiptId == receiptId && x.Status == "Posted"));
    }

    [PostgresFact]
    public async Task Concurrent_supplier_returns_cannot_overreturn_receipt_and_post_distinct_drafts_once()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        Guid receiptId;
        Guid lineId;
        Guid firstReturnId;
        Guid secondReturnId;
        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            var receipt = await service.ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 11, 28), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 10m, 5m) });
            receiptId = receipt.Id;
            lineId = receipt.Lines.Single().Id;
            var first = await service.CreateSupplierReturnAsync(companyId, receiptId,
                new DateTime(2026, 11, 29), "First concurrent return",
                new[] { new SupplierReturnLineRequest(lineId, 6m) }, Guid.NewGuid());
            var second = await service.CreateSupplierReturnAsync(companyId, receiptId,
                new DateTime(2026, 11, 29), "Second concurrent return",
                new[] { new SupplierReturnLineRequest(lineId, 4m) }, Guid.NewGuid());
            firstReturnId = first.Id;
            secondReturnId = second.Id;

            var overReturn = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateSupplierReturnAsync(companyId, receiptId,
                    new DateTime(2026, 11, 29), "Excess return",
                    new[] { new SupplierReturnLineRequest(lineId, 1m) }, Guid.NewGuid()));
            Assert.Contains("unreturned quantity", overReturn.Message);
        }

        async Task<(Guid Id, bool Success, string? Error)> PostAsync(Guid id)
        {
            await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
            try
            {
                await CreateSupplyChainService(ctx).PostSupplierReturnAsync(companyId, id, Guid.NewGuid());
                return (id, true, null);
            }
            catch (InvalidOperationException ex)
            {
                return (id, false, ex.Message);
            }
        }

        // Distinct drafts race on the same PO/GRN line. Both are valid in aggregate (6 + 4),
        // and both must post exactly once without losing the serialized available-quantity check.
        var outcomes = await Task.WhenAll(PostAsync(firstReturnId), PostAsync(secondReturnId));
        Assert.All(outcomes, x => Assert.True(x.Success, x.Error));
        await using (var duplicateContext = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateSupplyChainService(duplicateContext).PostSupplierReturnAsync(
                    companyId, firstReturnId, Guid.NewGuid()));
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal(0m, (await verify.PurchaseOrderLines.SingleAsync(x => x.Id == po.Lines.Single().Id)).QuantityReceived);
        Assert.Equal(2, await verify.SupplierReturns.CountAsync(x => x.Status == "Posted"));
        Assert.Equal(0, await verify.SupplierReturns.CountAsync(x => x.Status == "Draft"));
        Assert.Equal(10m, await verify.SupplierReturnLines.Where(x =>
            x.SupplierReturnId == firstReturnId || x.SupplierReturnId == secondReturnId)
            .SumAsync(x => x.Quantity));
        Assert.Equal(3, await verify.InventoryMovements.CountAsync(x => x.CompanyId == companyId));
    }

    private static async Task<(Guid TenantId, Guid VendorId, Guid ItemId, Guid OtherItemId)> SeedCompanyAsync(
        TestDb db, Guid companyId, ValuationMethod valuationMethod = ValuationMethod.FIFO,
        bool mapSupplierToVendor = true)
    {
        var tenantId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var otherItemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var grniAccountId = Guid.NewGuid();
        var ppvAccountId = Guid.NewGuid();

        await using var seed = db.NewContext(companyId, tenantId: tenantId);
        seed.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "GRN test tenant", IsActive = true
        });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "GRN test company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.Vendors.Add(new Vendor
        {
            Id = vendorId, CompanyId = companyId,
            Code = "V-GRN", Name = "GRN Supplier", IsApproved = true, Currency = "USD",
            TaxClearanceValidTo = new DateTime(2027, 12, 31), RegistrationValidTo = new DateTime(2027, 12, 31)
        });
        seed.Suppliers.Add(new Supplier
        {
            Id = vendorId, CompanyId = companyId,
            Code = "S-GRN", Name = "GRN Supplier", Currency = "USD", IsActive = true,
            ProcurementVendorId = mapSupplierToVendor ? vendorId : null,
            ProcurementVendorLinkedAtUtc = mapSupplierToVendor ? new DateTime(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc) : null,
            ProcurementVendorLinkedBy = mapSupplierToVendor ? Guid.NewGuid() : null,
            ProcurementVendorLinkReason = mapSupplierToVendor ? "Seeded fixture confirms both records are the same legal counterparty." : null,
            ProcurementVendorLinkEvidenceReference = mapSupplierToVendor ? "TEST-KYC-GRN-001" : null
        });
        seed.GlAccounts.AddRange(
            new GlAccount
            {
                Id = assetAccountId, CompanyId = companyId,
                Code = "1400", Name = "Inventory Asset", Type = GlAccountType.Asset, Currency = "USD"
            },
            new GlAccount
            {
                Id = cogsAccountId, CompanyId = companyId,
                Code = "5000", Name = "Cost of Sales", Type = GlAccountType.Expense, Currency = "USD"
            },
            new GlAccount
            {
                Id = grniAccountId, CompanyId = companyId,
                Code = "2190", Name = "Goods Received Not Invoiced", Type = GlAccountType.Liability, Currency = "USD"
            },
            new GlAccount
            {
                Id = ppvAccountId, CompanyId = companyId,
                Code = "5105", Name = "Purchase price variance", Type = GlAccountType.Expense, Currency = "USD"
            });
        seed.CompanySettings.AddRange(
            new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = grniAccountId.ToString() },
            new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.purchasePriceVarianceAccountId", Value = ppvAccountId.ToString() });
        seed.InventoryItems.AddRange(
            new InventoryItem
            {
                Id = itemId, CompanyId = companyId,
                Sku = "GRN-001", Name = "Primary item", UnitOfMeasure = "EA",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                ValuationMethod = valuationMethod, QuantityOnHand = 0m
            },
            new InventoryItem
            {
                Id = otherItemId, CompanyId = companyId,
                Sku = "GRN-002", Name = "Different item", UnitOfMeasure = "EA",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 0m
            });
        await seed.SaveChangesAsync();
        return (tenantId, vendorId, itemId, otherItemId);
    }

    private static SupplyChainService CreateSupplyChainService(ApexErpDbContext db)
    {
        var audit = new AuditService(db);
        var gl = new GlPostingService(db, audit, new JournalControlOptions());
        return new SupplyChainService(db, new InventoryService(db, gl));
    }

    private static async Task<PurchaseOrder> CreateApprovedPoAsync(
        TestDb db, Guid companyId, Guid tenantId, Guid vendorId, Guid itemId, decimal quantity)
    {
        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = CreateSupplyChainService(ctx);
        var po = await service.CreatePurchaseOrderAsync(companyId, vendorId,
            new DateTime(2026, 11, 27), null,
            new[] { new PoLineRequest(itemId, quantity, 5m) });
        return await service.ApproveAsync(companyId, po.Id, Guid.NewGuid());
    }

    [PostgresFact]
    public async Task Invalid_later_GRN_line_rolls_back_earlier_inventory_and_GL_postings()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        var poLineId = po.Lines.Single().Id;

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReceiveGoodsAsync(
                companyId, po.Id, new DateTime(2026, 11, 27), null,
                new[]
                {
                    new GrnLineRequest(poLineId, seeded.ItemId, 5m, 5m),
                    new GrnLineRequest(poLineId, seeded.OtherItemId, 1m, 5m)
                }));
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedPo = await verify.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
        var item = await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
        Assert.Equal(PurchaseOrderStatus.Approved, persistedPo.Status);
        Assert.Equal(0m, persistedPo.Lines.Single().QuantityReceived);
        Assert.Equal(0m, item.QuantityOnHand);
        Assert.Empty(await verify.GoodsReceipts.ToListAsync());
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_GRNs_are_serialised_and_cannot_over_receive_a_PO_line()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        var poLineId = po.Lines.Single().Id;

        async Task<bool> ReceiveSixAsync()
        {
            await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
            var service = CreateSupplyChainService(ctx);
            try
            {
                await service.ReceiveGoodsAsync(companyId, po.Id, new DateTime(2026, 11, 27), null,
                    new[] { new GrnLineRequest(poLineId, seeded.ItemId, 6m, 5m) });
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(ReceiveSixAsync(), ReceiveSixAsync());
        Assert.Single(outcomes, x => x);

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedPo = await verify.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
        var item = await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
        Assert.Equal(6m, persistedPo.Lines.Single().QuantityReceived);
        Assert.Equal(PurchaseOrderStatus.Partial, persistedPo.Status);
        Assert.Equal(6m, item.QuantityOnHand);
        Assert.Single(await verify.GoodsReceipts.ToListAsync());
        Assert.Single(await verify.InventoryMovements.ToListAsync());
        Assert.Single(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task AP_invoice_inherits_fund_centre_and_active_commitment_from_its_po()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var poId = Guid.NewGuid();
        var commitmentId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var apControlAccountId = Guid.NewGuid();
        var vatInputAccountId = Guid.NewGuid();
        var whtPayableAccountId = Guid.NewGuid();
        var inventoryItemId = Guid.NewGuid();
        var inventoryAssetAccountId = Guid.NewGuid();
        var inventoryOffsetAccountId = Guid.NewGuid();
        var inventoryGrniAccountId = Guid.NewGuid();
        var inventoryPpvAccountId = Guid.NewGuid();
        var poLineId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "AP commitment linkage test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "ap-project-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "AP", LastName = "Project Manager"
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-AP-01",
                Name = "AP procurement project", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SUP-AP-01",
                Name = "AP commitment supplier", Currency = "USD",
                ProcurementVendorId = vendorId,
                ProcurementVendorLinkedAtUtc = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc),
                ProcurementVendorLinkedBy = managerId,
                ProcurementVendorLinkReason = "Matched against the approved procurement counterparty.",
                ProcurementVendorLinkEvidenceReference = "VENDOR-KYC-AP-001"
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "VEN-AP-01",
                Name = "AP commitment vendor", IsApproved = true,
                TaxClearanceValidTo = new DateTime(2027, 12, 31),
                RegistrationValidTo = new DateTime(2027, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = expenseAccountId, CompanyId = companyId, Code = "5200",
                    Name = "Programme Expense", Type = GlAccountType.Expense, Currency = "USD"
                },
                new GlAccount
                {
                    Id = apControlAccountId, CompanyId = companyId, Code = "2100",
                    Name = "Trade payables", Type = GlAccountType.Liability, Currency = "USD"
                },
                new GlAccount
                {
                    Id = vatInputAccountId, CompanyId = companyId, Code = "1150",
                    Name = "VAT input", Type = GlAccountType.Asset, Currency = "USD"
                },
                new GlAccount
                {
                    Id = whtPayableAccountId, CompanyId = companyId, Code = "2200",
                    Name = "Withholding tax payable", Type = GlAccountType.Liability, Currency = "USD"
                },
                new GlAccount
                {
                    Id = inventoryAssetAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory asset", Type = GlAccountType.Asset, Currency = "USD"
                },
                new GlAccount
                {
                    Id = inventoryOffsetAccountId, CompanyId = companyId, Code = "5100",
                    Name = "Inventory COGS", Type = GlAccountType.Expense, Currency = "USD"
                },
                new GlAccount
                {
                    Id = inventoryGrniAccountId, CompanyId = companyId, Code = "2190",
                    Name = "Goods Received Not Invoiced", Type = GlAccountType.Liability, Currency = "USD"
                },
                new GlAccount
                {
                    Id = inventoryPpvAccountId, CompanyId = companyId, Code = "5201",
                    Name = "Purchase price variance", Type = GlAccountType.Expense, Currency = "USD"
                });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = inventoryGrniAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.purchasePriceVarianceAccountId", Value = inventoryPpvAccountId.ToString() });
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId, CompanyId = companyId, Code = "VOTE-AP",
                Name = "AP Vote", Level = FundCentreLevel.Vote,
                FinancialYear = 2026, AppropriationAmount = 1000m
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = inventoryItemId, CompanyId = companyId, Sku = "AP-INV-01",
                Name = "Programme delivery item", UnitOfMeasure = "EA",
                AssetAccountId = inventoryAssetAccountId, CogsAccountId = inventoryOffsetAccountId,
                ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 0m
            });
            seed.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId, CompanyId = companyId, VendorId = vendorId,
                PoNo = "PO-AP-LINK", IssueDate = new DateTime(2026, 3, 1),
                Status = PurchaseOrderStatus.Approved, Total = 100m, Currency = "USD",
                FundCentreId = fundCentreId, ProjectId = projectId,
                Lines = new List<PurchaseOrderLine>
                {
                    new()
                    {
                        Id = poLineId, InventoryItemId = inventoryItemId,
                        QuantityOrdered = 1m, QuantityReceived = 0m,
                        UnitCost = 100m, LineTotal = 100m
                    }
                }
            });
            seed.Commitments.Add(new Commitment
            {
                Id = commitmentId, CompanyId = companyId, FundCentreId = fundCentreId,
                PurchaseOrderId = poId, Amount = 100m, RealisedAmount = 0m,
                Status = CommitmentStatus.Active, CommittedDate = new DateTime(2026, 3, 1)
            });
            await seed.SaveChangesAsync();
        }

        // This fixture intentionally uses a legacy company without a tenant assignment.
        // Keep the service context aligned with the seeded company rather than inventing
        // a tenant id that would hide the company behind the tenant query filter.
        // Commitment realisation is an audited posting event and must carry the authenticated
        // actor from the AP request context, just as the production API does.
        await using var ctx = db.NewContext(companyId, managerId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var publicSector = new PublicSectorService(ctx, audit);
        var ap = new ApService(ctx, gl, publicSector: publicSector);
        var supplyChain = new SupplyChainService(ctx, new InventoryService(ctx, gl));
        var receivedGoods = await supplyChain.ReceiveGoodsAsync(companyId, poId, new DateTime(2026, 3, 5), null,
            new[] { new GrnLineRequest(poLineId, inventoryItemId, 1m, 100m) });
        var commitmentBeforeInvoice = await ctx.Commitments.SingleAsync(x => x.Id == commitmentId);
        Assert.Equal(0m, commitmentBeforeInvoice.RealisedAmount);
        Assert.Equal(CommitmentStatus.Active, commitmentBeforeInvoice.Status);

        var invoice = await ap.CreateInvoiceAsync(companyId, supplierId, new DateTime(2026, 3, 10),
            "USD", 1m,
            new[] { new ApInvoiceLineRequest("Programme delivery", 0.75m, 100m, null, expenseAccountId, inventoryItemId) },
            purchaseOrderId: poId);

        Assert.Equal(fundCentreId, invoice.FundCentreId);
        Assert.Equal(commitmentId, invoice.CommitmentId);
        Assert.Equal(projectId, invoice.ProjectId);
        Assert.Equal(poId, invoice.PurchaseOrderId);
        Assert.Equal(poLineId, Assert.Single(invoice.Lines).PurchaseOrderLineId);

        await ap.PostInvoiceAsync(companyId, invoice.Id, apControlAccountId,
            vatInputAccountId, whtPayableAccountId);
        var invoiceJournal = await ctx.JournalEntries.Include(j => j.Lines)
            .SingleAsync(j => j.Reference == invoice.InvoiceNo);
        var projectGrniClearing = Assert.Single(invoiceJournal.Lines.Where(l => l.GlAccountId == inventoryGrniAccountId));
        Assert.Equal(projectId, projectGrniClearing.ProjectId);
        var partiallyRealised = await ctx.Commitments.SingleAsync(x => x.Id == commitmentId);
        Assert.Equal(75m, partiallyRealised.RealisedAmount);
        Assert.Equal(CommitmentStatus.Active, partiallyRealised.Status);

        var finalInvoice = await ap.CreateInvoiceAsync(companyId, supplierId, new DateTime(2026, 3, 11),
            "USD", 1m,
            new[] { new ApInvoiceLineRequest("Programme delivery", 0.25m, 100m, null, expenseAccountId, inventoryItemId) },
            purchaseOrderId: poId);
        await ap.PostInvoiceAsync(companyId, finalInvoice.Id, apControlAccountId,
            vatInputAccountId, whtPayableAccountId);

        Assert.Equal(projectId, finalInvoice.ProjectId);
        var grniJournalLines = await ctx.JournalEntries.Include(j => j.Lines)
            .SelectMany(j => j.Lines).Where(l => l.GlAccountId == inventoryGrniAccountId).ToListAsync();
        Assert.Equal(100m, grniJournalLines.Sum(l => l.Debit));
        Assert.Equal(100m, grniJournalLines.Sum(l => l.Credit));
        Assert.Empty(await ctx.JournalEntries.Include(j => j.Lines)
            .SelectMany(j => j.Lines).Where(l => l.GlAccountId == inventoryPpvAccountId).ToListAsync());

        var fullyRealised = await ctx.Commitments.SingleAsync(x => x.Id == commitmentId);
        Assert.Equal(100m, fullyRealised.RealisedAmount);
        Assert.Equal(CommitmentStatus.Released, fullyRealised.Status);
        Assert.NotNull(fullyRealised.ReleasedDate);
        Assert.Equal(InvoiceStatus.Posted, (await ctx.ApInvoices.SingleAsync(x => x.Id == invoice.Id)).Status);
        Assert.Equal(InvoiceStatus.Posted, (await ctx.ApInvoices.SingleAsync(x => x.Id == finalInvoice.Id)).Status);

        var procurementReconciliation = await supplyChain.GetProcurementLifecycleReconciliationAsync(companyId, poId);
        Assert.True(procurementReconciliation.Reconciled, string.Join("; ", procurementReconciliation.Exceptions));
        Assert.Equal(100m, procurementReconciliation.PurchaseOrderAmount);
        Assert.Equal(100m, procurementReconciliation.GoodsReceivedAmount);
        Assert.Equal(100m, procurementReconciliation.InventoryReceiptJournalAmount);
        Assert.Equal(100m, procurementReconciliation.PostedApInvoiceBaseAmount);
        Assert.Equal(100m, procurementReconciliation.CommitmentAmount);
        Assert.Equal(100m, procurementReconciliation.CommitmentLedgerAmount);
        Assert.Equal(100m, procurementReconciliation.CommitmentLedgerRealisedAmount);
        Assert.Equal(0m, procurementReconciliation.CommitmentLedgerOutstandingAmount);
        Assert.Equal(0m, procurementReconciliation.PaymentAllocationVariance);

        // This is a read-only acceptance query. Use the company-scoped context without the
        // posting actor so the legacy no-tenant fixture exercises the same company boundary as
        // its seed, while the AP posting path above remains actor-attributed.
        await using var reconciliationContext = db.NewContext(companyId);
        var reconciliationService = new PublicSectorService(reconciliationContext,
            new AuditService(reconciliationContext));
        var budgetReconciliation = await reconciliationService.GetFundCentreReconciliationAsync(companyId, fundCentreId);
        Assert.True(budgetReconciliation.Reconciled, string.Join("; ", budgetReconciliation.Exceptions));
        Assert.Equal(0m, budgetReconciliation.OutstandingCommitments);
        var commitmentReconciliation = Assert.Single(budgetReconciliation.Commitments);
        Assert.Equal(100m, commitmentReconciliation.CommitmentAmount);
        Assert.Equal(100m, commitmentReconciliation.AggregateRealisedAmount);
        Assert.Equal(100m, commitmentReconciliation.LedgerAmount);
        Assert.Equal(100m, commitmentReconciliation.LedgerRealisedAmount);
        Assert.Equal(0m, commitmentReconciliation.LedgerOutstandingAmount);
        Assert.Equal(100m, commitmentReconciliation.PostedApInvoiceAmount);
        Assert.Equal(0m, commitmentReconciliation.InvoiceVariance);

        // Two independent authenticated service contexts race to reverse the final AP invoice.
        // Exactly one may create a compensating journal or commitment-ledger event.
        async Task<bool> TryReverseFinalInvoice()
        {
            await using var concurrentContext = db.NewContext(companyId, managerId);
            var concurrentAudit = new AuditService(concurrentContext);
            var concurrentGl = new GlPostingService(concurrentContext, concurrentAudit, new JournalControlOptions());
            var concurrentPublicSector = new PublicSectorService(concurrentContext, concurrentAudit);
            var concurrentAp = new ApService(concurrentContext, concurrentGl, publicSector: concurrentPublicSector);
            try
            {
                await concurrentAp.ReverseInvoiceAsync(companyId, finalInvoice.Id,
                    new DateTime(2026, 3, 12), "Supplier invoice cancelled before settlement.", managerId);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }

        var concurrentResults = await Task.WhenAll(TryReverseFinalInvoice(), TryReverseFinalInvoice());
        Assert.Single(concurrentResults.Where(x => x));
        // The reversal is performed by independent contexts. Clear this context's earlier
        // tracked invoice/journal/commitment snapshots before verifying the committed state.
        ctx.ChangeTracker.Clear();
        var reversedInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == finalInvoice.Id);
        Assert.Equal(InvoiceStatus.Cancelled, reversedInvoice.Status);
        Assert.Equal(finalInvoice.JournalEntryId, reversedInvoice.JournalEntryId);
        Assert.NotNull(reversedInvoice.ReversalJournalEntryId);
        Assert.NotNull(reversedInvoice.ReversedAtUtc);
        Assert.Equal(managerId, reversedInvoice.ReversedBy);
        var originalJournal = await ctx.JournalEntries.SingleAsync(x => x.Id == finalInvoice.JournalEntryId);
        var compensatingJournal = await ctx.JournalEntries.SingleAsync(x => x.Id == reversedInvoice.ReversalJournalEntryId);
        Assert.Equal(JournalStatus.Reversed, originalJournal.Status);
        Assert.Equal(originalJournal.Id, compensatingJournal.ReversalOfId);
        Assert.Equal(JournalStatus.Posted, compensatingJournal.Status);
        var reopenedCommitment = await ctx.Commitments.SingleAsync(x => x.Id == commitmentId);
        Assert.Equal(75m, reopenedCommitment.RealisedAmount);
        Assert.Equal(CommitmentStatus.Active, reopenedCommitment.Status);
        var reversalEvent = await ctx.CommitmentLedgerEntries.SingleAsync(x =>
            x.CommitmentId == commitmentId && x.EventType == "RealisationReversed" &&
            x.SourceReference == $"AP:{finalInvoice.InvoiceNo}:{finalInvoice.Id:D}");
        Assert.Equal(-25m, reversalEvent.RealisedAmountDelta);
        Assert.Equal(25m, reversalEvent.OutstandingAmount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ap.ReverseInvoiceAsync(companyId,
            finalInvoice.Id, new DateTime(2026, 3, 12), "Duplicate reversal attempt.", managerId));

        var exactInvoiceReversalId = reversedInvoice.ReversalJournalEntryId!.Value;
        var exactInvoiceReversedAt = reversedInvoice.ReversedAtUtc!.Value;
        reversedInvoice.ReversalJournalEntryId = finalInvoice.JournalEntryId;
        await ctx.SaveChangesAsync();
        var mismatchedInvoicePointer = await supplyChain.GetProcurementLifecycleReconciliationAsync(companyId, poId);
        Assert.Contains(mismatchedInvoicePointer.Exceptions,
            x => x.Contains(finalInvoice.InvoiceNo, StringComparison.Ordinal));
        reversedInvoice.ReversalJournalEntryId = exactInvoiceReversalId;
        reversedInvoice.ReversedAtUtc = exactInvoiceReversedAt;
        await ctx.SaveChangesAsync();

        reversedInvoice.ReversedAtUtc = new DateTime(2026, 3, 11);
        await ctx.SaveChangesAsync();
        var mismatchedInvoiceReversalDate = await supplyChain.GetProcurementLifecycleReconciliationAsync(companyId, poId);
        Assert.Contains(mismatchedInvoiceReversalDate.Exceptions,
            x => x.Contains(finalInvoice.InvoiceNo, StringComparison.Ordinal));
        reversedInvoice.ReversedAtUtc = exactInvoiceReversedAt;
        await ctx.SaveChangesAsync();

        // The cancelled invoice's quantity is released from the PO-line match. The remaining
        // unbilled receipt quantity can now be returned, and the procurement bridge reconciles
        // to the still-posted invoice plus the exact source GRN return.
        var releasedQuantityReturn = await supplyChain.CreateSupplierReturnAsync(companyId,
            receivedGoods.Id, new DateTime(2026, 3, 13), "Return the quantity released by AP invoice reversal",
            new[] { new SupplierReturnLineRequest(receivedGoods.Lines.Single().Id, 0.25m) }, managerId);
        var postedReleasedReturn = await supplyChain.PostSupplierReturnAsync(companyId,
            releasedQuantityReturn.Id, Guid.NewGuid());
        Assert.Equal("Posted", postedReleasedReturn.Status);
        var afterReturn = await supplyChain.GetProcurementLifecycleReconciliationAsync(companyId, poId);
        Assert.True(afterReturn.Reconciled, string.Join("; ", afterReturn.Exceptions));
        Assert.Equal(75m, afterReturn.GoodsReceivedAmount);
        Assert.Equal(75m, afterReturn.InventoryReceiptJournalAmount);
        Assert.Equal(75m, afterReturn.PostedApInvoiceBaseAmount);

        // Posted compensating journals are immutable. A rejected tamper attempt must
        // leave the source reversal evidence and procurement reconciliation unchanged.
        await using (var tamperContext = db.NewContext(companyId, managerId))
        {
            var alteredReversalLine = await tamperContext.JournalLines.FirstAsync(x =>
                x.JournalEntryId == compensatingJournal.Id);
            if (alteredReversalLine.Debit > 0m)
                alteredReversalLine.Debit += 1m;
            else
                alteredReversalLine.Credit += 1m;
            var immutabilityError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => tamperContext.SaveChangesAsync());
            Assert.Contains("immutable", immutabilityError.Message, StringComparison.OrdinalIgnoreCase);
        }
        var protectedReversalReconciliation = await supplyChain.GetProcurementLifecycleReconciliationAsync(
            companyId, poId);
        Assert.True(protectedReversalReconciliation.Reconciled,
            string.Join("; ", protectedReversalReconciliation.Exceptions));

        // Existing supplier-payment allocations block reversal without changing the posted invoice.
        var paymentId = Guid.NewGuid();
        ctx.ApPayments.Add(new ApPayment
        {
            Id = paymentId, CompanyId = companyId, PaymentNo = "PAY-REVERSAL-GUARD",
            SupplierId = supplierId, PaymentDate = new DateTime(2026, 3, 12),
            Currency = "USD", Amount = 1m, PaymentMethod = PaymentMethod.BankTransfer
        });
        ctx.ApPaymentAllocations.Add(new ApPaymentAllocation
        {
            Id = Guid.NewGuid(), ApPaymentId = paymentId, ApInvoiceId = invoice.Id, AmountApplied = 1m
        });
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ap.ReverseInvoiceAsync(companyId,
            invoice.Id, new DateTime(2026, 3, 12), "Must not reverse settled invoice.", managerId));
        Assert.Equal(InvoiceStatus.Posted, (await ctx.ApInvoices.SingleAsync(x => x.Id == invoice.Id)).Status);
    }

    [PostgresFact]
    public async Task Purchase_order_creation_rejects_empty_lines_before_database_mutation()
    {
        await using var db = await TestDb.CreateAsync();
        await using var ctx = db.NewContext(Guid.NewGuid());
        var audit = new AuditService(ctx);
        var service = new SupplyChainService(ctx, new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions())));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreatePurchaseOrderAsync(Guid.NewGuid(), Guid.NewGuid(),
                new DateTime(2026, 12, 1), null, Array.Empty<PoLineRequest>()));

        Assert.Empty(await ctx.PurchaseOrders.ToListAsync());
    }

    [PostgresFact]
    public async Task Purchase_order_creation_rejects_invalid_line_quantities_before_vendor_lookup()
    {
        await using var db = await TestDb.CreateAsync();
        await using var ctx = db.NewContext(Guid.NewGuid());
        var audit = new AuditService(ctx);
        var service = new SupplyChainService(ctx, new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions())));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreatePurchaseOrderAsync(Guid.NewGuid(), Guid.NewGuid(),
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(Guid.NewGuid(), 0m, 10m) }));

        Assert.Empty(await ctx.PurchaseOrders.ToListAsync());
    }

    [PostgresFact]
    public async Task Goods_receipt_rejects_a_price_that_differs_from_the_approved_purchase_order()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);

        await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
        var service = CreateSupplyChainService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReceiveGoodsAsync(companyId, po.Id, new DateTime(2026, 11, 28), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 1m, 6m) }));

        Assert.Contains("must match the approved purchase-order price", error.Message);
        var unchanged = await ctx.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
        Assert.Equal(0m, unchanged.Lines.Single().QuantityReceived);
        Assert.Empty(await ctx.GoodsReceipts.ToListAsync());
        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
    }

    [PostgresFact]
    public async Task Purchase_order_creation_rejects_a_blacklisted_vendor()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
        var vendor = await ctx.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
        vendor.IsBlacklisted = true;
        vendor.BlacklistedReason = "Compliance investigation";
        await ctx.SaveChangesAsync();

        var service = CreateSupplyChainService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 1m, 10m) }));

        Assert.Contains("approved, non-blacklisted vendors", error.Message);
        Assert.Empty(await ctx.PurchaseOrders.ToListAsync());
    }

    [PostgresFact]
    public async Task Purchase_order_approval_rechecks_vendor_document_validity()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        Guid poId;
        await using (var create = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(create);
            var po = await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 1), null,
                new[] { new PoLineRequest(seeded.ItemId, 1m, 10m) });
            poId = po.Id;
            var vendor = await create.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
            vendor.TaxClearanceValidTo = new DateTime(2026, 11, 30);
            await create.SaveChangesAsync();
        }

        await using var approve = db.NewContext(companyId, tenantId: seeded.TenantId);
        var serviceToApprove = CreateSupplyChainService(approve);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serviceToApprove.ApproveAsync(companyId, poId, Guid.NewGuid()));

        Assert.Contains("document-compliant at purchase-order approval", error.Message);
        Assert.Equal(PurchaseOrderStatus.Draft,
            (await approve.PurchaseOrders.SingleAsync(x => x.Id == poId)).Status);
    }

    [PostgresFact]
    public async Task Goods_receipt_rejects_a_supplier_blacklisted_after_purchase_order_approval()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        Guid poLineId;
        await using (var read = db.NewContext(companyId, tenantId: seeded.TenantId))
            poLineId = await read.PurchaseOrderLines.Where(x => x.PurchaseOrderId == po.Id)
                .Select(x => x.Id).SingleAsync();

        await using (var update = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var vendor = await update.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
            vendor.IsBlacklisted = true;
            vendor.BlacklistedReason = "New adverse supplier finding";
            await update.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateSupplyChainService(ctx).ReceiveGoodsAsync(companyId, po.Id,
                    new DateTime(2026, 11, 28), null,
                    new[] { new GrnLineRequest(poLineId, seeded.ItemId, 2m, 5m) }));
            Assert.Contains("blacklisted", error.Message);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal(PurchaseOrderStatus.Approved, (await verify.PurchaseOrders.SingleAsync(x => x.Id == po.Id)).Status);
        Assert.Empty(await verify.GoodsReceipts.ToListAsync());
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Goods_receipt_rejects_supplier_clearance_expired_before_receipt_date()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        Guid poLineId;
        await using (var read = db.NewContext(companyId, tenantId: seeded.TenantId))
            poLineId = await read.PurchaseOrderLines.Where(x => x.PurchaseOrderId == po.Id)
                .Select(x => x.Id).SingleAsync();

        await using (var update = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var vendor = await update.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
            vendor.TaxClearanceValidTo = new DateTime(2026, 11, 27);
            await update.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateSupplyChainService(ctx).ReceiveGoodsAsync(companyId, po.Id,
                    new DateTime(2026, 11, 28), null,
                    new[] { new GrnLineRequest(poLineId, seeded.ItemId, 2m, 5m) }));
            Assert.Contains("valid on the goods-receipt date", error.Message);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal(PurchaseOrderStatus.Approved, (await verify.PurchaseOrders.SingleAsync(x => x.Id == po.Id)).Status);
        Assert.Empty(await verify.GoodsReceipts.ToListAsync());
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Goods_receipt_rejects_a_warehouse_outside_the_company()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);

        await using var ctx = db.NewContext(companyId, tenantId: seeded.TenantId);
        var service = CreateSupplyChainService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReceiveGoodsAsync(companyId, po.Id, new DateTime(2026, 11, 28),
                Guid.NewGuid(),
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 1m, 5m) }));

        Assert.Contains("warehouse is not active in this company", error.Message);
        Assert.Empty(await ctx.GoodsReceipts.ToListAsync());
        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
    }


    [PostgresFact]
    public async Task Supplier_return_invoice_matching_uses_exact_PO_line_when_same_item_is_repeated()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        Guid poId;
        Guid firstPoLineId;
        Guid secondPoLineId;
        Guid secondReceiptLineId;
        Guid returnId;

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(ctx);
            var po = await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 11, 27), null,
                new[]
                {
                    new PoLineRequest(seeded.ItemId, 4m, 5m),
                    new PoLineRequest(seeded.ItemId, 4m, 8m)
                });
            po = await service.ApproveAsync(companyId, po.Id, Guid.NewGuid());
            poId = po.Id;
            firstPoLineId = po.Lines.OrderBy(x => x.UnitCost).First().Id;
            secondPoLineId = po.Lines.OrderBy(x => x.UnitCost).Last().Id;
            var receipt = await service.ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 11, 28), null,
                new[]
                {
                    new GrnLineRequest(firstPoLineId, seeded.ItemId, 4m, 5m),
                    new GrnLineRequest(secondPoLineId, seeded.ItemId, 4m, 8m)
                });
            secondReceiptLineId = receipt.Lines.Single(x => x.PurchaseOrderLineId == secondPoLineId).Id;

            var item = await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
            var invoice = new ApInvoice
            {
                CompanyId = companyId, SupplierId = seeded.VendorId,
                InvoiceNo = "AP-REPEATED-ITEM-001", InvoiceDate = new DateTime(2026, 11, 29),
                DueDate = new DateTime(2026, 12, 29), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 20m, Total = 20m, Outstanding = 20m,
                Status = InvoiceStatus.Posted, PurchaseOrderId = po.Id, MatchStatus = "Matched"
            };
            invoice.Lines.Add(new ApInvoiceLine
            {
                ApInvoiceId = invoice.Id, InventoryItemId = seeded.ItemId,
                PurchaseOrderLineId = firstPoLineId, Description = "First priced line",
                Quantity = 4m, UnitCost = 5m, LineSubtotal = 20m, LineTotal = 20m,
                GlAccountId = item.CogsAccountId
            });
            ctx.ApInvoices.Add(invoice);
            await ctx.SaveChangesAsync();

            var supplierReturn = await service.CreateSupplierReturnAsync(companyId, receipt.Id,
                new DateTime(2026, 11, 30), "Return second same-item PO line", new[]
                {
                    new SupplierReturnLineRequest(secondReceiptLineId, 4m)
                }, Guid.NewGuid());
            Assert.Equal(4m, supplierReturn.Lines.Single().Quantity);
            Assert.Equal("Draft", supplierReturn.Status);
            returnId = supplierReturn.Id;
        }

        async Task<(bool Success, string? Error)> TryPostSupplierReturnAsync(Guid postingUser)
        {
            await using var postingContext = db.NewContext(companyId, tenantId: seeded.TenantId);
            var postingService = CreateSupplyChainService(postingContext);
            try
            {
                var posted = await postingService.PostSupplierReturnAsync(companyId, returnId, postingUser);
                return (posted.Status == "Posted", null);
            }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
        }
        var concurrentPosts = await Task.WhenAll(
            TryPostSupplierReturnAsync(Guid.NewGuid()),
            TryPostSupplierReturnAsync(Guid.NewGuid()));
        Assert.Single(concurrentPosts.Where(x => x.Success));
        Assert.Single(concurrentPosts.Where(x => !x.Success));

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var lines = await verify.PurchaseOrderLines.Where(x => x.PurchaseOrderId == poId)
            .OrderBy(x => x.UnitCost).ToListAsync();
        Assert.Equal(4m, lines.Single(x => x.Id == firstPoLineId).QuantityReceived);
        Assert.Equal(0m, lines.Single(x => x.Id == secondPoLineId).QuantityReceived);
        Assert.Equal("Posted", (await verify.SupplierReturns.SingleAsync(x => x.Id == returnId)).Status);
        Assert.Equal(-4m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.MovementType == MovementType.SupplierReturn)
            .SumAsync(x => x.Quantity));
    }

    [PostgresFact]
    public async Task Full_GRN_reversal_after_AP_invoice_reversal_clears_inventory_GRNI_and_supplier_liability()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 2m);
        var receiptId = Guid.Empty;
        var invoiceId = Guid.Empty;
        var returnId = Guid.Empty;
        var grniAccountId = Guid.Empty;
        var apControlAccountId = Guid.NewGuid();
        var vatInputAccountId = Guid.NewGuid();
        var whtPayableAccountId = Guid.NewGuid();

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var supply = CreateSupplyChainService(ctx);
            var receipt = await supply.ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 11, 28), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 2m, 5m) });
            receiptId = receipt.Id;

            ctx.GlAccounts.AddRange(
                new GlAccount { Id = apControlAccountId, CompanyId = companyId, Code = "2100", Name = "Accounts payable control", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatInputAccountId, CompanyId = companyId, Code = "1410", Name = "VAT input", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = whtPayableAccountId, CompanyId = companyId, Code = "2150", Name = "Withholding tax payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            await ctx.SaveChangesAsync();

            var grniSetting = await ctx.CompanySettings.SingleAsync(x =>
                x.CompanyId == companyId && x.Key == "inventory.accounting.grniAccountId");
            grniAccountId = Guid.Parse(grniSetting.Value);
            var audit = new AuditService(ctx);
            var settings = new SettingsService(ctx);
            var governance = new GovernanceService(ctx, audit, settings);
            var match = new ApMatchService(ctx, settings, audit, governance);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var ap = new ApService(ctx, gl, match);
            var item = await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId);
            var invoice = await ap.CreateInvoiceAsync(companyId, seeded.VendorId,
                new DateTime(2026, 11, 29), "USD", 1m,
                new[] { new ApInvoiceLineRequest("Received inventory", 2m, 5m, null,
                    item.CogsAccountId, seeded.ItemId, PurchaseOrderLineId: po.Lines.Single().Id) },
                purchaseOrderId: po.Id);
            var postedInvoice = await ap.PostInvoiceAsync(companyId, invoice.Id,
                apControlAccountId, vatInputAccountId, whtPayableAccountId);
            Assert.Equal(InvoiceStatus.Posted, postedInvoice.Status);
            invoiceId = postedInvoice.Id;

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                supply.CreateSupplierReturnAsync(companyId, receiptId,
                    new DateTime(2026, 11, 30), "Attempt full return before AP reversal",
                    null, Guid.NewGuid(), isFullGrnReversal: true));

            var reversedInvoice = await ap.ReverseInvoiceAsync(companyId, invoiceId,
                new DateTime(2026, 12, 1), "Supplier returned the complete receipt", Guid.NewGuid());
            Assert.Equal(InvoiceStatus.Cancelled, reversedInvoice.Status);
            Assert.NotNull(reversedInvoice.ReversalJournalEntryId);

            var supplierReturn = await supply.CreateSupplierReturnAsync(companyId, receiptId,
                new DateTime(2026, 12, 2), "Full GRN reversal after AP invoice reversal",
                null, Guid.NewGuid(), isFullGrnReversal: true);
            var postedReturn = await supply.PostSupplierReturnAsync(companyId, supplierReturn.Id, Guid.NewGuid());
            returnId = postedReturn.Id;
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedInvoice = await verify.ApInvoices.SingleAsync(x => x.Id == invoiceId);
        Assert.Equal(InvoiceStatus.Cancelled, persistedInvoice.Status);
        Assert.NotNull(persistedInvoice.ReversalJournalEntryId);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
        Assert.Equal(0m, (await verify.PurchaseOrderLines.SingleAsync(x => x.Id == po.Lines.Single().Id)).QuantityReceived);
        Assert.Equal("Posted", (await verify.SupplierReturns.SingleAsync(x => x.Id == returnId)).Status);

        var grniBalance = await verify.JournalEntries
            .Where(x => x.CompanyId == companyId &&
                (x.Status == JournalStatus.Posted || x.Status == JournalStatus.Reversed))
            .SelectMany(x => x.Lines).Where(x => x.GlAccountId == grniAccountId)
            .SumAsync(x => x.BaseDebit - x.BaseCredit);
        var apBalance = await verify.JournalEntries
            .Where(x => x.CompanyId == companyId &&
                (x.Status == JournalStatus.Posted || x.Status == JournalStatus.Reversed))
            .SelectMany(x => x.Lines).Where(x => x.GlAccountId == apControlAccountId)
            .SumAsync(x => x.BaseDebit - x.BaseCredit);
        Assert.Equal(0m, grniBalance);
        Assert.Equal(0m, apBalance);
    }


    [PostgresFact]
    public async Task Invoiced_supplier_return_requires_and_preserves_exact_AP_invoice_line_attribution()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        Guid receiptId;
        Guid receiptLineId;
        Guid invoiceLineId;
        var supplierId = Guid.NewGuid();
        var preparer = Guid.NewGuid();

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var receipt = await CreateSupplyChainService(ctx).ReceiveGoodsAsync(companyId, po.Id,
                new DateTime(2026, 12, 1), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 10m, 5m) });
            receiptId = receipt.Id;
            receiptLineId = receipt.Lines.Single().Id;

            var invoice = new ApInvoice
            {
                CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-SR-LINK-001",
                InvoiceDate = new DateTime(2026, 12, 2), DueDate = new DateTime(2027, 1, 1),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 50m, VatAmount = 0m,
                WhtAmount = 0m, Total = 50m, Outstanding = 50m, Status = InvoiceStatus.Posted,
                PurchaseOrderId = po.Id,
                Lines = new List<ApInvoiceLine>
                {
                    new()
                    {
                        Description = "Exact PO receipt invoice line", InventoryItemId = seeded.ItemId,
                        PurchaseOrderLineId = po.Lines.Single().Id, Quantity = 10m, UnitCost = 5m,
                        LineSubtotal = 50m, LineVat = 0m, LineTotal = 50m,
                        GlAccountId = (await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).AssetAccountId
                    }
                }
            };
            ctx.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SUP-SR-LINK",
                Name = "Supplier return attribution test", Currency = "USD"
            });
            ctx.ApInvoices.Add(invoice);
            await ctx.SaveChangesAsync();
            invoiceLineId = invoice.Lines.Single().Id;

            var missingAttribution = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateSupplyChainService(ctx).CreateSupplierReturnAsync(companyId, receiptId,
                    new DateTime(2026, 12, 3), "Invoiced goods without source line",
                    new[] { new SupplierReturnLineRequest(receiptLineId, 2m) }, preparer));
            Assert.Contains("exact posted AP invoice line", missingAttribution.Message);

            var draft = await CreateSupplyChainService(ctx).CreateSupplierReturnAsync(companyId, receiptId,
                new DateTime(2026, 12, 3), "Return two invoiced units",
                new[] { new SupplierReturnLineRequest(receiptLineId, 2m, invoiceLineId) }, preparer);
            Assert.Equal(invoiceLineId, draft.Lines.Single().ApInvoiceLineId);
            var posted = await CreateSupplyChainService(ctx).PostSupplierReturnAsync(companyId, draft.Id, Guid.NewGuid());
            Assert.Equal("Posted", posted.Status);

            // A settled or partly settled invoice remains a valid posted source for a supplier return.
            // Procurement reconciliation must not mistake payment status for an invoice reversal.
            invoice.Status = InvoiceStatus.Paid;
            await ctx.SaveChangesAsync();
            var paidSourceReconciliation = await CreateSupplyChainService(ctx)
                .GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.DoesNotContain(paidSourceReconciliation.Exceptions,
                x => x.Contains("invalid or non-posted AP invoice-line source link"));

            invoice.Status = InvoiceStatus.Partial;
            await ctx.SaveChangesAsync();
            var partialSourceReconciliation = await CreateSupplyChainService(ctx)
                .GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.DoesNotContain(partialSourceReconciliation.Exceptions,
                x => x.Contains("invalid or non-posted AP invoice-line source link"));
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var persistedLine = await verify.SupplierReturnLines.SingleAsync(x => x.ApInvoiceLineId == invoiceLineId);
        Assert.Equal(2m, persistedLine.Quantity);
        Assert.Equal(8m, (await verify.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
    }


    [PostgresFact]
    public async Task Supplier_return_creates_tax_source_linked_credit_applies_reverses_and_reissues_with_historical_ageing()
    {
        static DateTime UtcDate(int day) => new(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId, mapSupplierToVendor: false);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        var supplierId = seeded.VendorId;
        var invoiceNo = "AP-CREDIT-SOURCE-001";
        var targetInvoiceNo = "AP-CREDIT-TARGET-001";
        var invoiceDate = UtcDate(2);
        var returnDate = UtcDate(3);
        var creditDate = UtcDate(4);
        var apControlId = Guid.NewGuid();
        var vatInputId = Guid.NewGuid();
        var whtPayableId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankSubledgerId = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();
        var vatMappingId = Guid.NewGuid();
        var whtMappingId = Guid.NewGuid();
        Guid sourceInvoiceId;
        Guid sourceInvoiceLineId;
        Guid targetInvoiceId;
        Guid returnId;
        Guid creditNoteId;

        await using (var ctx = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            ctx.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = UtcDate(1), EndDate = UtcDate(31),
                Status = PeriodStatus.Open
            });
            var supplier = await ctx.Suppliers.SingleAsync(x => x.Id == supplierId);
            supplier.WhtApplicable = true;
            supplier.WhtRate = 0.10m;
            ctx.GlAccounts.AddRange(
                new GlAccount { Id = apControlId, CompanyId = companyId, Code = "2100", Name = "AP control", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = vatInputId, CompanyId = companyId, Code = "1415", Name = "VAT input", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = whtPayableId, CompanyId = companyId, Code = "2215", Name = "WHT payable", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5200", Name = "Operating expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1010", Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD" });
            ctx.BankAccounts.Add(new BankAccount
            {
                Id = bankSubledgerId, CompanyId = companyId, Name = "Operating bank",
                AccountNo = "CREDIT-TEST-001", BankName = "Test bank", Currency = "USD",
                GlAccountId = bankAccountId
            });
            ctx.TaxCodes.Add(new TaxCode
            {
                Id = taxCodeId, CompanyId = companyId, Code = "VAT-10-CREDIT",
                Name = "VAT 10 percent", Rate = 0.10m, Type = TaxType.VAT,
                EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), IsActive = true
            });
            ctx.TaxAccountMappings.AddRange(
                new TaxAccountMapping
                {
                    Id = vatMappingId, CompanyId = companyId, TaxType = TaxType.VAT,
                    Purpose = "AP-VAT-INPUT", TaxCodeId = taxCodeId, GlAccountId = vatInputId,
                    VersionNumber = 1, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(),
                    SubmittedAt = invoiceDate.AddDays(-1), ApprovedBy = Guid.NewGuid(), ApprovedAt = invoiceDate.AddDays(-1)
                },
                new TaxAccountMapping
                {
                    Id = whtMappingId, CompanyId = companyId, TaxType = TaxType.WHT,
                    Purpose = "AP-WHT-PAYABLE", TaxCodeId = null, GlAccountId = whtPayableId,
                    VersionNumber = 1, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(),
                    SubmittedAt = invoiceDate.AddDays(-1), ApprovedBy = Guid.NewGuid(), ApprovedAt = invoiceDate.AddDays(-1)
                });
            await ctx.SaveChangesAsync();

            var audit = new AuditService(ctx);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var ap = new ApService(ctx, gl);
            var supply = CreateSupplyChainService(ctx);
            var receipt = await supply.ReceiveGoodsAsync(companyId, po.Id, invoiceDate, null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 10m, 5m) });

            var grniAccountText = (await ctx.CompanySettings.SingleAsync(x =>
                x.CompanyId == companyId && x.Key == "inventory.accounting.grniAccountId")).Value;
            var grniAccountId = Guid.Parse(grniAccountText);
            var sourceJournal = await gl.PostAsync(companyId, invoiceDate, JournalSource.AP,
                "AP source invoice", invoiceNo,
                new[]
                {
                    new GlLineRequest(grniAccountId,
                        50m, 0m, "USD", 1m, null, "GRNI clearing for purchase-order line " + po.Lines.Single().Id.ToString("N")),
                    new GlLineRequest(vatInputId, 5m, 0m, "USD", 1m, null, "VAT input", null, null, taxCodeId),
                    new GlLineRequest(whtPayableId, 0m, 5m, "USD", 1m, null, "WHT withheld, payable to ZIMRA"),
                    new GlLineRequest(apControlId, 0m, 50m, "USD", 1m, null, "AP: " + invoiceNo)
                });

            var sourceInvoice = new ApInvoice
            {
                CompanyId = companyId, SupplierId = supplierId, InvoiceNo = invoiceNo,
                InvoiceDate = invoiceDate, DueDate = UtcDate(31),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 50m, VatAmount = 5m,
                WhtAmount = 5m, Total = 55m, Outstanding = 0m, Status = InvoiceStatus.Posted,
                JournalEntryId = sourceJournal.Id, PurchaseOrderId = po.Id,
                Lines = new List<ApInvoiceLine>
                {
                    new()
                    {
                        Description = "Ten units returned in part", InventoryItemId = seeded.ItemId,
                        PurchaseOrderLineId = po.Lines.Single().Id, Quantity = 10m, UnitCost = 5m,
                        TaxCodeId = taxCodeId, LineSubtotal = 50m, LineVat = 5m, LineTotal = 55m,
                        GlAccountId = (await ctx.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).AssetAccountId
                    }
                }
            };
            ctx.ApInvoices.Add(sourceInvoice);
            await ctx.SaveChangesAsync();
            sourceInvoiceId = sourceInvoice.Id;
            sourceInvoiceLineId = sourceInvoice.Lines.Single().Id;
            var paymentJournal = await gl.PostAsync(companyId, UtcDate(3), JournalSource.AP,
                "Settlement of source AP invoice", "PAY-CREDIT-SOURCE-001",
                new[]
                {
                    new GlLineRequest(apControlId, 50m, 0m, "USD", 1m, null, "AP payment allocation"),
                    new GlLineRequest(bankAccountId, 0m, 50m, "USD", 1m, null, "Bank settlement")
                });
            ctx.ApPayments.Add(new ApPayment
            {
                CompanyId = companyId, SupplierId = supplierId, PaymentNo = "PAY-CREDIT-SOURCE-001",
                PaymentDate = UtcDate(3), Currency = "USD", Amount = 50m,
                PaymentMethod = PaymentMethod.BankTransfer, BankAccountId = bankSubledgerId,
                PreparedBy = Guid.NewGuid(), AuthorisedBy = Guid.NewGuid(), AuthorisedAt = UtcDate(3),
                JournalEntryId = paymentJournal.Id,
                Allocations = { new ApPaymentAllocation { Id = Guid.NewGuid(), ApInvoiceId = sourceInvoiceId, AmountApplied = 50m } }
            });
            await ctx.SaveChangesAsync();
            var vatJournalLine = sourceJournal.Lines.Single(x => x.GlAccountId == vatInputId);
            var whtJournalLine = sourceJournal.Lines.Single(x => x.GlAccountId == whtPayableId);
            ctx.InvoiceTaxComponents.AddRange(
                new InvoiceTaxComponent
                {
                    CompanyId = companyId, InvoiceKind = "AP", InvoiceId = sourceInvoiceId,
                    InvoiceLineId = sourceInvoiceLineId, TaxCodeId = taxCodeId, TaxType = TaxType.VAT,
                    TaxableBase = 50m, Rate = 0.10m, Amount = 5m, GlAccountId = vatInputId,
                    TaxAccountMappingId = vatMappingId, MappingVersionNumber = 1,
                    JournalEntryId = sourceJournal.Id, JournalLineId = vatJournalLine.Id
                },
                new InvoiceTaxComponent
                {
                    CompanyId = companyId, InvoiceKind = "AP", InvoiceId = sourceInvoiceId,
                    TaxType = TaxType.WHT, TaxableBase = 50m, Rate = 0.10m, Amount = 5m,
                    GlAccountId = whtPayableId, TaxAccountMappingId = whtMappingId,
                    MappingVersionNumber = 1, JournalEntryId = sourceJournal.Id, JournalLineId = whtJournalLine.Id
                });
            await ctx.SaveChangesAsync();
            // Tax evidence is created only after the invoice reaches Posted; settlement may
            // then transition the invoice to Paid without invalidating its immutable evidence.
            sourceInvoice.Status = InvoiceStatus.Paid;
            await ctx.SaveChangesAsync();

            var targetJournal = await gl.PostAsync(companyId, invoiceDate, JournalSource.AP,
                "AP target invoice", targetInvoiceNo,
                new[]
                {
                    new GlLineRequest(expenseId, 20m, 0m, "USD", 1m, null, "Operating expense"),
                    new GlLineRequest(apControlId, 0m, 20m, "USD", 1m, null, "AP: " + targetInvoiceNo)
                });
            var targetInvoice = new ApInvoice
            {
                CompanyId = companyId, SupplierId = supplierId, InvoiceNo = targetInvoiceNo,
                InvoiceDate = invoiceDate, DueDate = UtcDate(31),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 20m, VatAmount = 0m,
                WhtAmount = 0m, Total = 20m, Outstanding = 20m, Status = InvoiceStatus.Posted,
                JournalEntryId = targetJournal.Id
            };
            ctx.ApInvoices.Add(targetInvoice);
            await ctx.SaveChangesAsync();
            targetInvoiceId = targetInvoice.Id;

            var accrualOriginal = await gl.PostAsync(companyId, UtcDate(2), JournalSource.Accrual,
                "Matched PO accrual", "ACR-AP-CREDIT-001",
                new[]
                {
                    new GlLineRequest(expenseId, 5m, 0m, "USD", 1m, null, "Accrued operating expense"),
                    new GlLineRequest(apControlId, 0m, 5m, "USD", 1m, null, "Accrued liability")
                }, CancellationToken.None, Guid.NewGuid());
            var accrualReversal = await gl.ReverseAsync(companyId, accrualOriginal.Id, UtcDate(5),
                "Matched to AP invoice " + targetInvoiceNo, CancellationToken.None, Guid.NewGuid());
            var matchedAccrual = new AccrualSchedule
            {
                CompanyId = companyId, Description = "Matched PO accrual", Amount = 5m, Currency = "USD",
                AccrualDate = UtcDate(2), ExpenseAccountId = expenseId,
                AccruedLiabilityAccountId = apControlId, SupplierId = supplierId,
                AutoReverse = true, Status = "Matched", JournalEntryId = accrualOriginal.Id,
                ReversalJournalEntryId = accrualReversal.Id, MatchedApInvoiceId = sourceInvoiceId,
                CreatedBy = Guid.NewGuid()
            };
            ctx.AccrualSchedules.Add(matchedAccrual);
            await ctx.SaveChangesAsync();

            var draftReturn = await supply.CreateSupplierReturnAsync(companyId, receipt.Id,
                returnDate, "Return two invoiced units",
                new[] { new SupplierReturnLineRequest(receipt.Lines.Single().Id, 2m, sourceInvoiceLineId) },
                Guid.NewGuid());
            var postedReturn = await supply.PostSupplierReturnAsync(companyId, draftReturn.Id, Guid.NewGuid());
            Assert.Equal("Posted", postedReturn.Status);
            returnId = postedReturn.Id;

            var missingCrosswalk = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(companyId, returnId, creditDate));
            Assert.Contains("crosswalk", missingCrosswalk.Message, StringComparison.OrdinalIgnoreCase);
            supplier.ProcurementVendorId = po.VendorId;
            supplier.ProcurementVendorLinkedAtUtc = UtcDate(1);
            supplier.ProcurementVendorLinkedBy = Guid.NewGuid();
            supplier.ProcurementVendorLinkReason = "Verified against the procurement award and supplier KYC record.";
            supplier.ProcurementVendorLinkEvidenceReference = "KYC-AP-CREDIT-001";
            await ctx.SaveChangesAsync();

            // Recheck the entire source chain when drafting a credit note; a persisted
            // return line must not be able to redirect a credit to another inventory item.
            var returnedLine = postedReturn.Lines.Single();
            var originalReturnedItemId = returnedLine.InventoryItemId;
            var originalItem = await ctx.InventoryItems.SingleAsync(x => x.Id == originalReturnedItemId);
            var wrongItem = new InventoryItem
            {
                CompanyId = companyId, Sku = "AP-CREDIT-WRONG-ITEM",
                Name = "Wrong source item", AssetAccountId = originalItem.AssetAccountId,
                CogsAccountId = originalItem.CogsAccountId, IsActive = true
            };
            ctx.InventoryItems.Add(wrongItem);
            await ctx.SaveChangesAsync();
            returnedLine.InventoryItemId = wrongItem.Id;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(companyId, returnId, creditDate));
            returnedLine.InventoryItemId = originalReturnedItemId;
            await ctx.SaveChangesAsync();

            var notes = await ap.CreateSupplierCreditNotesFromReturnAsync(companyId, returnId, creditDate);
            var note = Assert.Single(notes);
            creditNoteId = note.Id;
            Assert.Equal(10m, note.Subtotal);
            Assert.Equal(1m, note.VatAmount);
            Assert.Equal(1m, note.WhtAmount);
            Assert.Equal(10m, note.SupplierCreditAmount);
            Assert.Equal(1m, Assert.Single(note.Lines).VatAmount);

            // Simulate a return cancellation committed by another request after this
            // DbContext tracked the Posted return. Posting must refresh the source header
            // after acquiring the PO lock rather than trusting that stale tracked status.
            await using (var competingContext = db.NewContext(companyId, tenantId: seeded.TenantId))
            {
                var competingReturn = await competingContext.SupplierReturns.SingleAsync(x => x.Id == returnId);
                competingReturn.Status = "Cancelled";
                await competingContext.SaveChangesAsync();
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.PostSupplierCreditNoteAsync(companyId, creditNoteId, Guid.NewGuid()));
            await using (var restoreContext = db.NewContext(companyId, tenantId: seeded.TenantId))
            {
                var restoredReturn = await restoreContext.SupplierReturns.SingleAsync(x => x.Id == returnId);
                restoredReturn.Status = "Posted";
                await restoreContext.SaveChangesAsync();
            }
            await ctx.Entry(postedReturn).ReloadAsync();

            // Revalidate again at posting, after the draft has been prepared. A changed
            // return-to-GRN item link must block the financial journal.
            returnedLine.InventoryItemId = Guid.NewGuid();
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.PostSupplierCreditNoteAsync(companyId, creditNoteId, Guid.NewGuid()));
            returnedLine.InventoryItemId = originalReturnedItemId;
            await ctx.SaveChangesAsync();

            var postedNote = await ap.PostSupplierCreditNoteAsync(companyId, creditNoteId, Guid.NewGuid());
            Assert.Equal(ApSupplierCreditNoteStatus.Posted, postedNote.Status);
            var creditJournal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Id == postedNote.JournalEntryId);
            Assert.Equal(creditJournal.Lines.Sum(x => x.Debit), creditJournal.Lines.Sum(x => x.Credit));
            Assert.Equal(10m, creditJournal.Lines.Where(x => x.GlAccountId == apControlId).Sum(x => x.Debit));
            Assert.Equal(1m, creditJournal.Lines.Where(x => x.GlAccountId == whtPayableId).Sum(x => x.Debit));
            Assert.Equal(1m, creditJournal.Lines.Where(x => x.GlAccountId == vatInputId).Sum(x => x.Credit));

            var application = await ap.ApplySupplierCreditAsync(companyId, creditNoteId,
                targetInvoiceId, 10m, UtcDate(5), Guid.NewGuid());
            Assert.Equal(10m, application.AppliedAmount);
            Assert.Equal(10m, (await ctx.ApInvoices.SingleAsync(x => x.Id == targetInvoiceId)).Outstanding);
            Assert.Equal(0m, (await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == creditNoteId)).CreditBalance);

            var ageingAfterApplication = await ap.GetAgeingAsync(companyId, new DateTime(2026, 12, 31));
            Assert.Equal(10m, Assert.Single(ageingAfterApplication).Total);

            await ap.ReverseSupplierCreditApplicationAsync(companyId, application.Id,
                UtcDate(6), Guid.NewGuid(), "Correct the credit allocation");
            Assert.Equal(20m, (await ctx.ApInvoices.SingleAsync(x => x.Id == targetInvoiceId)).Outstanding);
            Assert.Equal(10m, (await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == creditNoteId)).CreditBalance);
            var ageingAfterApplicationReversal = await ap.GetAgeingAsync(companyId, new DateTime(2026, 12, 31));
            // The reversed application restores the invoice balance and the unapplied
            // supplier credit offsets it in historical supplier-level ageing.
            Assert.Equal(10m, Assert.Single(ageingAfterApplicationReversal).Total);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseSupplierCreditNoteAsync(companyId, creditNoteId,
                    UtcDate(3), Guid.NewGuid(), "Reject backdated reversal"));
            Assert.Equal(ApSupplierCreditNoteStatus.Posted,
                (await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == creditNoteId)).Status);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseSupplierCreditNoteAsync(companyId, creditNoteId,
                    UtcDate(5), Guid.NewGuid(), "Reject reversal before allocation reversal"));

            await ap.ReverseSupplierCreditNoteAsync(companyId, creditNoteId,
                UtcDate(7), Guid.NewGuid(), "Correct the original credit note");
            Assert.Equal(ApSupplierCreditNoteStatus.Reversed,
                (await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == creditNoteId)).Status);
            var ageingAfterNoteReversal = await ap.GetAgeingAsync(companyId, new DateTime(2026, 12, 31));
            Assert.Equal(20m, Assert.Single(ageingAfterNoteReversal).Total);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(companyId, returnId, UtcDate(6)));

            var replacement = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
                companyId, returnId, UtcDate(8)));
            Assert.NotEqual(creditNoteId, replacement.Id);
            await ap.PostSupplierCreditNoteAsync(companyId, replacement.Id, Guid.NewGuid());
            var finalAgeing = await ap.GetAgeingAsync(companyId, new DateTime(2026, 12, 31));
            Assert.Equal(10m, Assert.Single(finalAgeing).Total);

            var reversedCreditNote = await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == creditNoteId);
            var exactCreditReversalId = reversedCreditNote.ReversalJournalEntryId!.Value;
            var exactCreditReversalDate = reversedCreditNote.ReversedAtUtc!.Value;
            reversedCreditNote.ReversalJournalEntryId = targetJournal.Id;
            await ctx.SaveChangesAsync();
            var mismatchedPointerReconciliation =
                await supply.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.Contains(mismatchedPointerReconciliation.Exceptions,
                x => x.Contains("supplier credit note", StringComparison.OrdinalIgnoreCase));

            reversedCreditNote.ReversalJournalEntryId = exactCreditReversalId;
            reversedCreditNote.ReversedAtUtc = UtcDate(6);
            await ctx.SaveChangesAsync();
            var mismatchedDateReconciliation =
                await supply.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.Contains(mismatchedDateReconciliation.Exceptions,
                x => x.Contains("supplier credit note", StringComparison.OrdinalIgnoreCase));

            reversedCreditNote.ReversedAtUtc = exactCreditReversalDate;
            await ctx.SaveChangesAsync();

            var exactAccrualReversalId = matchedAccrual.ReversalJournalEntryId!.Value;
            matchedAccrual.ReversalJournalEntryId = targetJournal.Id;
            await ctx.SaveChangesAsync();
            var mismatchedAccrualPointer = await supply.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.Contains(mismatchedAccrualPointer.Exceptions,
                x => x.Contains("Accrual", StringComparison.OrdinalIgnoreCase));
            matchedAccrual.ReversalJournalEntryId = exactAccrualReversalId;
            await ctx.SaveChangesAsync();

            var reconciliation = await supply.GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
            Assert.DoesNotContain(reconciliation.Exceptions, x => x.Contains("supplier credit note", StringComparison.OrdinalIgnoreCase));

            async Task<ApSupplierCreditApplication?> TryApplySixAsync()
            {
                await using var concurrentContext = db.NewContext(companyId, tenantId: seeded.TenantId);
                var concurrentAp = new ApService(concurrentContext,
                    new GlPostingService(concurrentContext, new AuditService(concurrentContext), new JournalControlOptions()));
                try
                {
                    return await concurrentAp.ApplySupplierCreditAsync(companyId, replacement.Id,
                        targetInvoiceId, 6m, UtcDate(9), Guid.NewGuid());
                }
                catch (InvalidOperationException) { return null; }
            }

            var concurrentApplications = await Task.WhenAll(TryApplySixAsync(), TryApplySixAsync());
            var winningApplication = Assert.Single(concurrentApplications.Where(x => x != null))!;
            await using (var concurrencyCheck = db.NewContext(companyId, tenantId: seeded.TenantId))
            {
                Assert.Equal(4m, (await concurrencyCheck.ApSupplierCreditNotes.SingleAsync(x => x.Id == replacement.Id)).CreditBalance);
                Assert.Equal(14m, (await concurrencyCheck.ApInvoices.SingleAsync(x => x.Id == targetInvoiceId)).Outstanding);
            }

            async Task<bool> TryReverseApplicationAsync()
            {
                await using var reverseContext = db.NewContext(companyId, tenantId: seeded.TenantId);
                var reverseAp = new ApService(reverseContext,
                    new GlPostingService(reverseContext, new AuditService(reverseContext), new JournalControlOptions()));
                try
                {
                    await reverseAp.ReverseSupplierCreditApplicationAsync(companyId, winningApplication.Id,
                        UtcDate(10), Guid.NewGuid(), "Reverse concurrency acceptance allocation");
                    return true;
                }
                catch (InvalidOperationException) { return false; }
            }

            var reversalResults = await Task.WhenAll(TryReverseApplicationAsync(), TryReverseApplicationAsync());
            Assert.Single(reversalResults.Where(x => x));
            await using (var reversalCheck = db.NewContext(companyId, tenantId: seeded.TenantId))
            {
                Assert.Equal(10m, (await reversalCheck.ApSupplierCreditNotes.SingleAsync(x => x.Id == replacement.Id)).CreditBalance);
                Assert.Equal(20m, (await reversalCheck.ApInvoices.SingleAsync(x => x.Id == targetInvoiceId)).Outstanding);
                Assert.NotNull((await reversalCheck.ApSupplierCreditApplications.SingleAsync(x => x.Id == winningApplication.Id)).ReversedAtUtc);
            }

            // An active supplier credit note must keep its source AP invoice from being
            // reversed, even when the source invoice itself is unpaid and otherwise reversible.
            var guardInvoiceNo = "AP-CREDIT-REVERSAL-GUARD";
            var guardJournal = await gl.PostAsync(companyId, UtcDate(11), JournalSource.AP,
                "Unpaid AP invoice with active supplier credit note", guardInvoiceNo,
                new[]
                {
                    new GlLineRequest(expenseId, 12m, 0m, "USD", 1m, null, "Operating expense"),
                    new GlLineRequest(apControlId, 0m, 12m, "USD", 1m, null, "AP: " + guardInvoiceNo)
                });
            var guardInvoice = new ApInvoice
            {
                CompanyId = companyId, SupplierId = supplierId, InvoiceNo = guardInvoiceNo,
                InvoiceDate = UtcDate(10), DueDate = UtcDate(31),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 12m, VatAmount = 0m,
                WhtAmount = 0m, Total = 12m, Outstanding = 12m, Status = InvoiceStatus.Posted,
                JournalEntryId = guardJournal.Id
            };
            ctx.ApInvoices.Add(guardInvoice);
            await ctx.SaveChangesAsync();

            var activeDraftCredit = new ApSupplierCreditNote
            {
                CompanyId = companyId, CreditNoteNo = "SCN-REVERSAL-GUARD-001",
                SupplierId = supplierId, SupplierReturnId = returnId, ApInvoiceId = guardInvoice.Id,
                CreditNoteDate = UtcDate(11), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 1m, VatAmount = 0m, WhtAmount = 0m, Total = 1m,
                SupplierCreditAmount = 1m, CreditBalance = 1m,
                ApControlAccountId = apControlId, Status = ApSupplierCreditNoteStatus.Draft
            };
            ctx.ApSupplierCreditNotes.Add(activeDraftCredit);
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseInvoiceAsync(companyId, guardInvoice.Id, UtcDate(12),
                    "Cannot reverse while a supplier credit note remains active", Guid.NewGuid()));
            Assert.Equal(InvoiceStatus.Posted,
                (await ctx.ApInvoices.SingleAsync(x => x.Id == guardInvoice.Id)).Status);
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        Assert.Equal(2m, (await verify.SupplierReturnLines.SingleAsync(x => x.ApInvoiceLineId == sourceInvoiceLineId)).Quantity);
        Assert.Equal(10m, (await verify.ApSupplierCreditNotes.SingleAsync(x => x.SupplierReturnId == returnId && x.Status == ApSupplierCreditNoteStatus.Posted)).CreditBalance);
        Assert.Equal(20m, (await verify.ApInvoices.SingleAsync(x => x.Id == sourceInvoiceId)).Outstanding +
            (await verify.ApInvoices.SingleAsync(x => x.Id == targetInvoiceId)).Outstanding);
    }


    [PostgresFact]
    public async Task Purchase_order_capture_reads_vendor_only_after_company_configuration_lock_is_acquired()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);

        await using var blocker = db.NewContext(companyId, tenantId: seeded.TenantId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<PurchaseOrder> Capture()
        {
            await using var context = db.NewContext(companyId, tenantId: seeded.TenantId);
            var service = CreateSupplyChainService(context);
            return await service.CreatePurchaseOrderAsync(companyId, seeded.VendorId,
                new DateTime(2026, 12, 20), null,
                new[] { new PoLineRequest(seeded.ItemId, 1m, 25m) });
        }

        var capture = Capture();
        await Task.Delay(150);
        Assert.False(capture.IsCompleted,
            "Purchase-order capture must wait for the shared company-accounting-configuration lock before reading its vendor.");

        await using (var blacklist = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var vendor = await blacklist.Vendors.SingleAsync(x => x.Id == seeded.VendorId);
            vendor.IsBlacklisted = true;
            await blacklist.SaveChangesAsync();
        }

        await held.CommitAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
        Assert.Contains("non-blacklisted", error.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        Assert.Empty(await verify.PurchaseOrders.Where(x => x.CompanyId == companyId).ToListAsync());
    }

}
