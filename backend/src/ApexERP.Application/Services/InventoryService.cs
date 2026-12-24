using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>
    /// Implements real FIFO and Weighted-Average (AVCO) perpetual inventory costing, and posts
    /// every movement to the GL (Inventory Asset debit / Cost of Sales credit and vice versa)
    /// as required by PRD Module 6 (Inventory).
    /// </summary>
    public class InventoryService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;

        public InventoryService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        /// <summary>Receive stock in (GRN, production receipt, positive adjustment).</summary>
        public Task<InventoryMovement> ReceiveAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, decimal unitCost, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null)
        {
            if (quantity <= 0m || unitCost < 0m || date == default)
                throw new InvalidOperationException("A valid receipt date, positive quantity and non-negative unit cost are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(
                    w => w.Id == warehouseId.Value && w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                    c => c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected cost centre does not belong to this company.");
                if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(
                    x => x.Id == fundCentreId.Value && x.CompanyId == companyId && !x.IsClosed, token))
                    throw new InvalidOperationException("The selected fund centre is closed or does not belong to this company.");
                if (grantId.HasValue && !await _db.Grants.AnyAsync(
                    x => x.Id == grantId.Value && x.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected grant does not belong to this company.");

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory movement company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                var movement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = date, MovementType = type, Quantity = quantity, UnitCost = unitCost, Reference = reference
                };
                _db.InventoryMovements.Add(movement);

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    _db.InventoryCostLayers.Add(new InventoryCostLayer
                    {
                        CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                        ReceiptDate = date, OriginalQuantity = quantity, RemainingQuantity = quantity,
                        UnitCost = unitCost, SourceMovementId = movement.Id
                    });
                    item.AverageCost = await WeightedAverageAfterReceiptAsync(item, quantity, unitCost, token);
                }
                else
                {
                    var existingValue = item.QuantityOnHand * item.AverageCost;
                    var incomingValue = quantity * unitCost;
                    var newQty = item.QuantityOnHand + quantity;
                    item.AverageCost = newQty == 0m ? 0m : Math.Round((existingValue + incomingValue) / newQty, 6);
                }

                item.QuantityOnHand += quantity;
                var totalValue = Math.Round(quantity * unitCost, 6);
                var offsetAccountId = await ResolveReceiptOffsetAccountAsync(companyId, item, type, token);
                var journal = await _gl.PostAsync(companyId, date, MapSource(type),
                    $"Stock receipt: {item.Sku} x{quantity}", reference,
                    new[]
                    {
                        new GlLineRequest(item.AssetAccountId, totalValue, 0m, functionalCurrency, 1m, costCentreId, "Inventory asset increase", fundCentreId, grantId, ProjectId: projectId),
                        new GlLineRequest(offsetAccountId, 0m, totalValue, functionalCurrency, 1m, costCentreId, "GRNI / WIP / inventory adjustment offset", fundCentreId, grantId, ProjectId: projectId)
                    }, token);

                movement.JournalEntryId = journal.Id;
                await _db.SaveChangesAsync(token);
                return movement;
            }, ct);
        }

        /// <summary>Issue stock out (sale, production issue, negative adjustment). Costs the issue using the
        /// item's configured valuation method and posts COGS.</summary>
        public Task<InventoryMovement> IssueAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null)
        {
            if (quantity <= 0m || date == default)
                throw new InvalidOperationException("A valid issue date and positive issue quantity are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(
                    w => w.Id == warehouseId.Value && w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                    c => c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected cost centre does not belong to this company.");
                if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(
                    x => x.Id == fundCentreId.Value && x.CompanyId == companyId && !x.IsClosed, token))
                    throw new InvalidOperationException("The selected fund centre is closed or does not belong to this company.");
                if (grantId.HasValue && !await _db.Grants.AnyAsync(
                    x => x.Id == grantId.Value && x.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected grant does not belong to this company.");
                if (warehouseId.HasValue)
                {
                    // A warehouse issue must be backed by stock physically recorded in that
                    // warehouse. The denormalised item balance is company-wide and must never
                    // authorise an issue from a different warehouse.
                    var warehouseOnHand = await _db.InventoryMovements
                        .Where(m => m.CompanyId == companyId && m.InventoryItemId == itemId &&
                            m.WarehouseId == warehouseId.Value)
                        .SumAsync(m => (decimal?)m.Quantity, token) ?? 0m;
                    if (warehouseOnHand < quantity)
                        throw new InvalidOperationException($"Insufficient stock for {item.Sku} in the selected warehouse: on hand {warehouseOnHand}, requested {quantity}.");
                }
                else if (item.QuantityOnHand < quantity)
                    throw new InvalidOperationException($"Insufficient stock for {item.Sku} company-wide: on hand {item.QuantityOnHand}, requested {quantity}.");
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory movement company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                var costOfIssue = item.ValuationMethod == ValuationMethod.FIFO
                    ? await ConsumeFifoLayersAsync(companyId, itemId, quantity, warehouseId, token)
                    : Math.Round(quantity * item.AverageCost, 6);
                item.QuantityOnHand -= quantity;

                var movement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = date, MovementType = type, Quantity = -quantity,
                    UnitCost = Math.Round(costOfIssue / quantity, 6), Reference = reference
                };
                _db.InventoryMovements.Add(movement);

                var debitAccountId = await ResolveIssueDebitAccountAsync(companyId, item, type, token);
                var journal = await _gl.PostAsync(companyId, date, MapSource(type),
                    $"Stock issue: {item.Sku} x{quantity}", reference,
                    new[]
                    {
                        new GlLineRequest(debitAccountId, costOfIssue, 0m, functionalCurrency, 1m, costCentreId, "COGS / WIP / inventory adjustment loss", fundCentreId, grantId, ProjectId: projectId),
                        new GlLineRequest(item.AssetAccountId, 0m, costOfIssue, functionalCurrency, 1m, costCentreId, "Inventory asset decrease", fundCentreId, grantId, ProjectId: projectId)
                    }, token);

                movement.JournalEntryId = journal.Id;
                await _db.SaveChangesAsync(token);
                return movement;
            }, ct);
        }

        /// <summary>
        /// Assigns an already-recorded company opening quantity to a warehouse. This changes only
        /// the location ledger, not company quantity or GL value. FIFO opening layers require an
        /// evidenced source unit cost; AVCO uses the existing company moving-average cost.
        /// </summary>
        public Task<InventoryMovement> AllocateOpeningStockAsync(Guid companyId, Guid itemId,
            Guid warehouseId, decimal quantity, DateTime openingDate, string evidenceReference,
            decimal? fifoUnitCost = null, CancellationToken ct = default)
        {
            if (warehouseId == Guid.Empty || quantity <= 0m || openingDate == default ||
                string.IsNullOrWhiteSpace(evidenceReference) || evidenceReference.Trim().Length > 120 ||
                (fifoUnitCost.HasValue && fifoUnitCost.Value < 0m))
                throw new InvalidOperationException("Opening-stock allocation requires a warehouse, positive quantity, valid opening date and source evidence reference.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory allocation company.");
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                if (!await _db.Warehouses.AnyAsync(w => w.Id == warehouseId &&
                    w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");

                var assignedQuantity = await _db.InventoryMovements
                    .Where(m => m.CompanyId == companyId && m.InventoryItemId == itemId && m.WarehouseId != null)
                    .SumAsync(m => (decimal?)m.Quantity, token) ?? 0m;
                var unallocatedQuantity = item.QuantityOnHand - assignedQuantity;
                if (unallocatedQuantity < -0.000001m)
                    throw new InvalidOperationException("The assigned warehouse movement ledger exceeds company on-hand quantity; reconcile before allocating stock.");
                if (unallocatedQuantity + 0.000001m < quantity)
                    throw new InvalidOperationException($"Opening-stock allocation exceeds the unassigned balance: available {Math.Max(0m, unallocatedQuantity)}, requested {quantity}.");
                if (openingDate.Date > DateTime.UtcNow.Date)
                    throw new InvalidOperationException("An opening-stock allocation date cannot be in the future.");

                var unassignedMovementQuantity = await _db.InventoryMovements
                    .Where(m => m.CompanyId == companyId && m.InventoryItemId == itemId && m.WarehouseId == null)
                    .SumAsync(m => (decimal?)m.Quantity, token) ?? 0m;
                // Existing unassigned receipts are transferred out of the null-warehouse bucket.
                // Any remaining unrecorded opening quantity is first established as an explicit
                // non-posting opening movement so the company movement ledger does not lose it.
                if (unassignedMovementQuantity < -0.000001m)
                    throw new InvalidOperationException("The null-warehouse movement ledger is negative; reconcile its source movements before allocating opening stock.");
                if (unassignedMovementQuantity > unallocatedQuantity + 0.000001m)
                    throw new InvalidOperationException("Unassigned movement quantity exceeds the remaining company stock; reconcile the null-warehouse movement ledger before allocation.");
                var openingQuantity = Math.Max(0m, quantity - unassignedMovementQuantity);
                var openingMovement = openingQuantity <= 0m ? null : new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                    MovementDate = openingDate, MovementType = MovementType.OpeningBalance,
                    Quantity = openingQuantity, Reference = $"OPENING-SOURCE:{evidenceReference.Trim()}"
                };
                var sourceMovement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                    MovementDate = openingDate, MovementType = MovementType.Transfer,
                    Quantity = -quantity, Reference = $"OPENING-ALLOC-SOURCE:{evidenceReference.Trim()}"
                };
                var destinationMovement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = openingDate, MovementType = MovementType.Transfer,
                    Quantity = quantity, Reference = $"OPENING-ALLOC:{evidenceReference.Trim()}"
                };
                if (openingMovement != null) _db.InventoryMovements.Add(openingMovement);
                _db.InventoryMovements.AddRange(sourceMovement, destinationMovement);

                decimal unitCost;
                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var sourceLayers = await _db.InventoryCostLayers
                        .Where(l => l.CompanyId == companyId && l.InventoryItemId == itemId &&
                            l.WarehouseId == null && l.RemainingQuantity > 0m)
                        .OrderBy(l => l.ReceiptDate).ThenBy(l => l.Id).ToListAsync(token);
                    var remaining = quantity;
                    decimal movedValue = 0m;
                    foreach (var layer in sourceLayers)
                    {
                        if (remaining <= 0m) break;
                        var moved = Math.Min(layer.RemainingQuantity, remaining);
                        layer.RemainingQuantity -= moved;
                        movedValue += moved * layer.UnitCost;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                            ReceiptDate = layer.ReceiptDate, OriginalQuantity = moved, RemainingQuantity = moved,
                            UnitCost = layer.UnitCost, SourceMovementId = destinationMovement.Id
                        });
                        remaining -= moved;
                    }
                    if (remaining > 0m)
                    {
                        if (!fifoUnitCost.HasValue)
                            throw new InvalidOperationException("The unassigned FIFO opening quantity has no cost-layer evidence. Supply a source-evidenced unit cost for the unlayered quantity.");
                        movedValue += remaining * fifoUnitCost.Value;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                            ReceiptDate = openingDate, OriginalQuantity = remaining, RemainingQuantity = remaining,
                            UnitCost = fifoUnitCost.Value, SourceMovementId = destinationMovement.Id
                        });
                    }
                    unitCost = Math.Round(movedValue / quantity, 6);
                }
                else
                {
                    if (item.AverageCost <= 0m)
                        throw new InvalidOperationException("AVCO opening-stock allocation requires a positive existing company average cost.");
                    unitCost = item.AverageCost;
                }

                if (openingMovement != null) openingMovement.UnitCost = unitCost;
                sourceMovement.UnitCost = unitCost;
                destinationMovement.UnitCost = unitCost;
                await _db.SaveChangesAsync(token);
                return destinationMovement;
            }, ct);
        }

        /// <summary>
        /// Moves stock between two active warehouses without changing company inventory value or
        /// posting an artificial expense/receipt pair. FIFO source layers are carried to the
        /// destination at their original costs; AVCO retains the item's company-wide moving average.
        /// Both movement legs and the layer transfer commit atomically.
        /// </summary>
        public Task<(InventoryMovement Outbound, InventoryMovement Inbound)> TransferAsync(
            Guid companyId, Guid itemId, Guid sourceWarehouseId, Guid destinationWarehouseId,
            decimal quantity, DateTime date, string? reference, CancellationToken ct = default)
        {
            if (sourceWarehouseId == Guid.Empty || destinationWarehouseId == Guid.Empty ||
                sourceWarehouseId == destinationWarehouseId || quantity <= 0m || date == default)
                throw new InvalidOperationException("A transfer requires two different warehouses, a positive quantity and a valid date.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory transfer company.");
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                var warehouses = await _db.Warehouses.Where(w => w.CompanyId == companyId && w.IsActive &&
                    (w.Id == sourceWarehouseId || w.Id == destinationWarehouseId)).ToListAsync(token);
                if (warehouses.Count != 2)
                    throw new InvalidOperationException("Both transfer warehouses must be active and belong to this company.");

                var sourceOnHand = await _db.InventoryMovements
                    .Where(m => m.CompanyId == companyId && m.InventoryItemId == itemId &&
                        m.WarehouseId == sourceWarehouseId)
                    .SumAsync(m => (decimal?)m.Quantity, token) ?? 0m;
                if (sourceOnHand < quantity)
                    throw new InvalidOperationException($"Insufficient stock in the source warehouse: on hand {sourceOnHand}, requested {quantity}.");

                var transferReference = string.IsNullOrWhiteSpace(reference)
                    ? $"TRANSFER-{Guid.NewGuid():N}"
                    : reference.Trim();
                var outbound = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceWarehouseId,
                    MovementDate = date, MovementType = MovementType.Transfer, Quantity = -quantity,
                    UnitCost = item.AverageCost, Reference = transferReference
                };
                var inbound = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = destinationWarehouseId,
                    MovementDate = date, MovementType = MovementType.Transfer, Quantity = quantity,
                    UnitCost = item.AverageCost, Reference = transferReference
                };
                _db.InventoryMovements.AddRange(outbound, inbound);

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layers = await _db.InventoryCostLayers
                        .Where(l => l.CompanyId == companyId && l.InventoryItemId == itemId &&
                            l.WarehouseId == sourceWarehouseId && l.RemainingQuantity > 0)
                        .OrderBy(l => l.ReceiptDate).ThenBy(l => l.Id).ToListAsync(token);
                    var remaining = quantity;
                    foreach (var layer in layers)
                    {
                        if (remaining <= 0m) break;
                        var moved = Math.Min(layer.RemainingQuantity, remaining);
                        layer.RemainingQuantity -= moved;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = destinationWarehouseId,
                            ReceiptDate = layer.ReceiptDate, OriginalQuantity = moved, RemainingQuantity = moved,
                            UnitCost = layer.UnitCost, SourceMovementId = inbound.Id
                        });
                        remaining -= moved;
                    }
                    if (remaining > 0m)
                        throw new InvalidOperationException("FIFO source layers do not support the warehouse transfer quantity; no transfer was posted.");
                    outbound.UnitCost = Math.Round(
                        _db.InventoryCostLayers.Local.Where(l => l.InventoryItemId == itemId &&
                            l.WarehouseId == destinationWarehouseId && l.SourceMovementId == inbound.Id)
                            .Sum(l => l.OriginalQuantity * l.UnitCost) / quantity, 6);
                    inbound.UnitCost = outbound.UnitCost;
                }

                await _db.SaveChangesAsync(token);
                return (outbound, inbound);
            }, ct);
        }

        /// <summary>Consumes the oldest remaining FIFO cost layers first and returns the total cost of the issue.</summary>
        private async Task<decimal> ConsumeFifoLayersAsync(Guid companyId, Guid itemId, decimal quantity,
            Guid? warehouseId, CancellationToken ct)
        {
            var query = _db.InventoryCostLayers
                .Where(l => l.CompanyId == companyId && l.InventoryItemId == itemId && l.RemainingQuantity > 0);
            if (warehouseId.HasValue)
                query = query.Where(l => l.WarehouseId == warehouseId.Value);
            var layers = await query
                .OrderBy(l => l.ReceiptDate).ThenBy(l => l.Id)
                .ToListAsync(ct);

            decimal remainingToConsume = quantity;
            decimal totalCost = 0m;
            foreach (var layer in layers)
            {
                if (remainingToConsume <= 0) break;
                var take = Math.Min(layer.RemainingQuantity, remainingToConsume);
                layer.RemainingQuantity -= take;
                totalCost += take * layer.UnitCost;
                remainingToConsume -= take;
            }

            if (remainingToConsume > 0)
                throw new InvalidOperationException("FIFO cost layers insufficient to cost the full issue quantity (data integrity issue).");

            return Math.Round(totalCost, 6);
        }

        private Task<decimal> WeightedAverageAfterReceiptAsync(InventoryItem item, decimal qty, decimal unitCost, CancellationToken ct)
        {
            var existingValue = item.QuantityOnHand * item.AverageCost;
            var incomingValue = qty * unitCost;
            var newQty = item.QuantityOnHand + qty;
            return Task.FromResult(newQty == 0 ? 0 : Math.Round((existingValue + incomingValue) / newQty, 6));
        }

        private static JournalSource MapSource(MovementType type) => type switch
        {
            MovementType.ProductionIssue or MovementType.ProductionReceipt => JournalSource.Manufacturing,
            MovementType.GRN => JournalSource.Procurement,
            _ => JournalSource.Inventory
        };

        private Task<Guid> ResolveReceiptOffsetAccountAsync(Guid companyId, InventoryItem item, MovementType type, CancellationToken ct)
        {
            return type switch
            {
                MovementType.GRN => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.grniAccountId", GlAccountType.Liability, "GRNI liability", ct),
                MovementType.ProductionReceipt => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", ct),
                MovementType.Adjustment => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.adjustmentGainAccountId", GlAccountType.Income, "inventory adjustment gain", ct),
                MovementType.Transfer => throw new InvalidOperationException("Use the controlled stock-transfer workflow; transfer postings cannot be inferred from a single receipt."),
                _ => Task.FromResult(item.CogsAccountId)
            };
        }

        private Task<Guid> ResolveIssueDebitAccountAsync(Guid companyId, InventoryItem item, MovementType type, CancellationToken ct)
        {
            return type switch
            {
                MovementType.ProductionIssue => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", ct),
                MovementType.Adjustment => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.adjustmentLossAccountId", GlAccountType.Expense, "inventory adjustment loss", ct),
                MovementType.Transfer => throw new InvalidOperationException("Use the controlled stock-transfer workflow; transfer postings cannot be inferred from a single issue."),
                _ => Task.FromResult(item.CogsAccountId)
            };
        }

        private async Task<Guid> ResolveConfiguredAccountAsync(Guid companyId, string key, GlAccountType expectedType,
            string description, CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(s => s.CompanyId == companyId && s.Key == key, ct);
            if (setting == null || !Guid.TryParse(setting.Value, out var accountId))
                throw new InvalidOperationException($"Configure the {description} GL account in Inventory > Accounting Setup before posting this movement.");
            if (!await _db.GlAccounts.AnyAsync(a => a.Id == accountId && a.CompanyId == companyId &&
                a.IsActive && a.IsPostable && a.Type == expectedType, ct))
                throw new InvalidOperationException($"The configured {description} account is missing, inactive, or has the wrong account type.");
            return accountId;
        }
    }
}
