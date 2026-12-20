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
    public async Task Warehouse_issue_cannot_consume_company_stock_or_fifo_layers_from_another_warehouse()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var firstWarehouseId = Guid.NewGuid();
        var secondWarehouseId = Guid.NewGuid();
        var movementDate = new DateTime(2026, 12, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse isolation test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = firstWarehouseId, CompanyId = companyId, Code = "WH-A", Name = "Warehouse A" },
                new Warehouse { Id = secondWarehouseId, CompanyId = companyId, Code = "WH-B", Name = "Warehouse B" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "WH-FIFO-001", Name = "Warehouse FIFO item",
                QuantityOnHand = 10m, AverageCost = 5m, ValuationMethod = ValuationMethod.FIFO,
                IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = firstWarehouseId,
                    MovementDate = movementDate, MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 5m
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = secondWarehouseId,
                    MovementDate = movementDate, MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 5m
                });
            seed.InventoryCostLayers.AddRange(
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = firstWarehouseId,
                    ReceiptDate = movementDate, OriginalQuantity = 5m, RemainingQuantity = 5m,
                    UnitCost = 5m, SourceMovementId = Guid.NewGuid()
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = secondWarehouseId,
                    ReceiptDate = movementDate, OriginalQuantity = 5m, RemainingQuantity = 5m,
                    UnitCost = 5m, SourceMovementId = Guid.NewGuid()
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var inventory = new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            inventory.IssueAsync(companyId, itemId, firstWarehouseId, 6m, new DateTime(2026, 12, 2),
                MovementType.Adjustment, "WAREHOUSE-OVERISSUE"));

        Assert.Contains("selected warehouse", error.Message, StringComparison.OrdinalIgnoreCase);
        var item = await ctx.InventoryItems.SingleAsync(x => x.Id == itemId);
        Assert.Equal(10m, item.QuantityOnHand);
        Assert.Equal(2, await ctx.InventoryMovements.CountAsync(x => x.InventoryItemId == itemId));
        Assert.Equal(5m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == firstWarehouseId)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(5m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == secondWarehouseId)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Empty(await ctx.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Fifo_warehouse_transfer_preserves_source_layer_costs_and_company_quantity()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var receiptDate = new DateTime(2026, 12, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "FIFO transfer test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "SRC", Name = "Source" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "DST", Name = "Destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FIFO-TRANSFER", Name = "FIFO transfer item",
                QuantityOnHand = 5m, AverageCost = 6.2m, ValuationMethod = ValuationMethod.FIFO, IsActive = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                MovementDate = receiptDate, MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 6.2m
            });
            seed.InventoryCostLayers.AddRange(
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                    ReceiptDate = receiptDate, OriginalQuantity = 2m, RemainingQuantity = 2m,
                    UnitCost = 5m, SourceMovementId = Guid.NewGuid()
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                    ReceiptDate = receiptDate.AddDays(1), OriginalQuantity = 3m, RemainingQuantity = 3m,
                    UnitCost = 7m, SourceMovementId = Guid.NewGuid()
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var inventory = new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));

        var result = await inventory.TransferAsync(companyId, itemId, sourceId, destinationId,
            4m, new DateTime(2026, 12, 3), "FIFO-TRANSFER-001");

        Assert.Equal(-4m, result.Outbound.Quantity);
        Assert.Equal(4m, result.Inbound.Quantity);
        Assert.Equal(result.Outbound.Reference, result.Inbound.Reference);
        var item = await ctx.InventoryItems.SingleAsync(x => x.Id == itemId);
        Assert.Equal(5m, item.QuantityOnHand);
        Assert.Equal(1m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == sourceId)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(4m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == destinationId)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(2, await ctx.InventoryCostLayers.CountAsync(x =>
            x.WarehouseId == destinationId && x.RemainingQuantity > 0m));
        Assert.Equal(0m, await ctx.JournalEntries.CountAsync());
    }

    [PostgresFact]
    public async Task Warehouse_fifo_issue_consumes_only_selected_warehouse_layers_and_posts_their_cost()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseA = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var adjustmentLossAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var receiptDate = new DateTime(2026, 12, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse FIFO issue test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = inventoryAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD"
                },
                new GlAccount
                {
                    Id = adjustmentLossAccountId, CompanyId = companyId, Code = "5900",
                    Name = "Inventory adjustment loss", Type = GlAccountType.Expense, Currency = "USD"
                });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId",
                Value = adjustmentLossAccountId.ToString()
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = warehouseA, CompanyId = companyId, Code = "FIFO-A", Name = "FIFO A" },
                new Warehouse { Id = warehouseB, CompanyId = companyId, Code = "FIFO-B", Name = "FIFO B" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FIFO-WH-ISSUE", Name = "FIFO warehouse issue",
                AssetAccountId = inventoryAccountId, CogsAccountId = adjustmentLossAccountId,
                QuantityOnHand = 10m, AverageCost = 8m, ValuationMethod = ValuationMethod.FIFO, IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseA,
                    MovementDate = receiptDate, MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 6.2m
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseB,
                    MovementDate = receiptDate, MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 11m
                });
            seed.InventoryCostLayers.AddRange(
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseA,
                    ReceiptDate = receiptDate, OriginalQuantity = 2m, RemainingQuantity = 2m,
                    UnitCost = 5m, SourceMovementId = Guid.NewGuid()
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseA,
                    ReceiptDate = receiptDate.AddDays(1), OriginalQuantity = 3m, RemainingQuantity = 3m,
                    UnitCost = 7m, SourceMovementId = Guid.NewGuid()
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseB,
                    ReceiptDate = receiptDate, OriginalQuantity = 5m, RemainingQuantity = 5m,
                    UnitCost = 11m, SourceMovementId = Guid.NewGuid()
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var inventory = new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));

        var movement = await inventory.IssueAsync(companyId, itemId, warehouseA, 3m,
            new DateTime(2026, 12, 2), MovementType.Adjustment, "FIFO-WH-ISSUE-001");

        Assert.Equal(-3m, movement.Quantity);
        Assert.Equal(5.666667m, movement.UnitCost);
        Assert.Equal(0m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == warehouseA &&
            x.UnitCost == 5m).SumAsync(x => x.RemainingQuantity));
        Assert.Equal(2m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == warehouseA &&
            x.UnitCost == 7m).SumAsync(x => x.RemainingQuantity));
        Assert.Equal(5m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == warehouseB)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(7m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        var journal = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(17m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(17m, journal.Lines.Sum(x => x.Credit));
    }

    [PostgresFact]
    public async Task Opening_fifo_stock_allocation_moves_unassigned_layers_without_changing_company_quantity_or_gl()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var openingDate = new DateTime(2026, 1, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Opening stock allocation test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "OPEN-01", Name = "Opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-FIFO-01", Name = "Opening FIFO stock",
                QuantityOnHand = 10m, AverageCost = 7m, ValuationMethod = ValuationMethod.FIFO, IsActive = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                MovementDate = openingDate, MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 7m,
                Reference = "OPENING-BALANCE"
            });
            seed.InventoryCostLayers.Add(new InventoryCostLayer
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                ReceiptDate = openingDate, OriginalQuantity = 10m, RemainingQuantity = 10m,
                UnitCost = 7m, SourceMovementId = Guid.NewGuid()
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var inventory = new InventoryService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));
        var movement = await inventory.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
            6m, openingDate, "OPENING-REGISTER-REF");

        Assert.Equal(6m, movement.Quantity);
        Assert.Equal(7m, movement.UnitCost);
        Assert.Equal(10m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(4m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == null)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(6m, await ctx.InventoryCostLayers.Where(x => x.WarehouseId == warehouseId)
            .SumAsync(x => x.RemainingQuantity));
        Assert.Equal(6m, await ctx.InventoryMovements.Where(x => x.WarehouseId == warehouseId)
            .SumAsync(x => x.Quantity));
        Assert.Empty(await ctx.JournalEntries.ToListAsync());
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
                Id = vendorId, CompanyId = companyId, Code = "GRN-V1", Name = "GRN Test Vendor"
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
    public async Task GRN_reversal_reverses_GL_and_inventory_layers_and_restores_PO_receipt_quantities()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var seeded = await SeedCompanyAsync(db, companyId);
        var po = await CreateApprovedPoAsync(db, companyId, seeded.TenantId,
            seeded.VendorId, seeded.ItemId, 10m);
        GoodsReceipt grn;
        Guid originalJournalId;
        Guid originalMovementId;

        await using (var receive = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(receive);
            grn = await service.ReceiveGoodsAsync(companyId, po.Id, new DateTime(2026, 11, 27), null,
                new[] { new GrnLineRequest(po.Lines.Single().Id, seeded.ItemId, 10m, 5m) });
            var movement = await receive.InventoryMovements.SingleAsync(x => x.Reference == grn.GrnNo);
            originalJournalId = movement.JournalEntryId!.Value;
            originalMovementId = movement.Id;
        }

        await using (var reverse = db.NewContext(companyId, tenantId: seeded.TenantId))
        {
            var service = CreateSupplyChainService(reverse);
            await service.ReverseGoodsReceiptAsync(companyId, grn.Id,
                new DateTime(2026, 12, 2), "Supplier rejected the delivered goods", Guid.NewGuid());
            var originalJournal = await reverse.JournalEntries.SingleAsync(x => x.Id == originalJournalId);
            var reversalJournal = await reverse.JournalEntries.SingleAsync(x => x.ReversalOfId == originalJournalId);
            Assert.Equal(JournalStatus.Reversed, originalJournal.Status);
            Assert.Equal(JournalStatus.Posted, reversalJournal.Status);
            var poAfter = await reverse.PurchaseOrders.Include(x => x.Lines).SingleAsync(x => x.Id == po.Id);
            Assert.Equal(PurchaseOrderStatus.Approved, poAfter.Status);
            Assert.Equal(0m, poAfter.Lines.Single().QuantityReceived);
            Assert.Equal(0m, (await reverse.InventoryItems.SingleAsync(x => x.Id == seeded.ItemId)).QuantityOnHand);
            Assert.Equal(0m, await reverse.InventoryCostLayers.Where(x => x.SourceMovementId == originalMovementId)
                .SumAsync(x => x.RemainingQuantity));
            var reversalMovement = await reverse.InventoryMovements.SingleAsync(x =>
                x.Reference == grn.GrnNo && x.Quantity < 0m);
            Assert.Equal(-10m, reversalMovement.Quantity);
            Assert.Equal(reversalJournal.Id, reversalMovement.JournalEntryId);
            Assert.True(await reverse.AuditLogs.AnyAsync(x => x.EntityId == grn.Id &&
                x.Action == "GoodsReceipt.Reversed"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReverseGoodsReceiptAsync(companyId, grn.Id,
                    new DateTime(2026, 12, 2), "Duplicate reversal", Guid.NewGuid()));
        }

        await using var verify = db.NewContext(companyId, tenantId: seeded.TenantId);
        var reconciliation = await CreateSupplyChainService(verify)
            .GetProcurementLifecycleReconciliationAsync(companyId, po.Id);
        Assert.Empty(reconciliation.Exceptions);
        var vendorPerformance = await CreateSupplyChainService(verify)
            .GetVendorPerformanceAsync(companyId, seeded.VendorId, new DateTime(2026, 12, 20));
        Assert.Equal(0m, vendorPerformance.ReceivedQuantity);
        Assert.Equal(0m, vendorPerformance.FulfilmentRatePct);
    }

    private static async Task<(Guid TenantId, Guid VendorId, Guid ItemId, Guid OtherItemId)> SeedCompanyAsync(
        TestDb db, Guid companyId)
    {
        var tenantId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var otherItemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var grniAccountId = Guid.NewGuid();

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
            });
        seed.CompanySettings.Add(new CompanySetting
        {
            CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = grniAccountId.ToString()
        });
        seed.InventoryItems.AddRange(
            new InventoryItem
            {
                Id = itemId, CompanyId = companyId,
                Sku = "GRN-001", Name = "Primary item", UnitOfMeasure = "EA",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 0m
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
                Name = "AP commitment supplier", Currency = "USD"
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "VEN-AP-01",
                Name = "AP commitment vendor"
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
        await supplyChain.ReceiveGoodsAsync(companyId, poId, new DateTime(2026, 3, 5), null,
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
    public async Task Unrecorded_opening_balance_allocation_creates_movement_ledger_source_without_gl_posting()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var openingDate = new DateTime(2026, 1, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Unrecorded opening balance test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "OPEN-02", Name = "Opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-FIFO-02", Name = "Unrecorded opening stock",
                QuantityOnHand = 10m, AverageCost = 5m, ValuationMethod = ValuationMethod.FIFO, IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var inventory = new InventoryService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        await inventory.AllocateOpeningStockAsync(companyId, itemId, warehouseId, 6m,
            openingDate, "OPENING-UNRECORDED-REF-1", 5m);
        await inventory.AllocateOpeningStockAsync(companyId, itemId, warehouseId, 4m,
            openingDate.AddDays(1), "OPENING-UNRECORDED-REF-2", 5m);

        var movements = await ctx.InventoryMovements.Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        var layers = await ctx.InventoryCostLayers.Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(10m, movements.Sum(x => x.Quantity));
        Assert.Equal(10m, movements.Where(x => x.MovementType == MovementType.OpeningBalance).Sum(x => x.Quantity));
        Assert.Equal(10m, movements.Where(x => x.WarehouseId == warehouseId).Sum(x => x.Quantity));
        Assert.Equal(0m, movements.Where(x => x.WarehouseId == null).Sum(x => x.Quantity));
        Assert.Equal(10m, layers.Where(x => x.WarehouseId == warehouseId).Sum(x => x.RemainingQuantity));
        Assert.Equal(50m, layers.Where(x => x.WarehouseId == warehouseId)
            .Sum(x => x.RemainingQuantity * x.UnitCost));
        Assert.Equal(10m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Empty(await ctx.JournalEntries.ToListAsync());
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

}
