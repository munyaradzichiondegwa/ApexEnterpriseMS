using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class CustomerReturnSourceIntegrityIntegrationTests
{
    private sealed record Seed(
        Guid TenantId, Guid CompanyId, Guid ActorId, Guid CustomerId, Guid ItemId,
        Guid WarehouseId, Guid SalesOrderId, Guid FirstSalesOrderLineId, Guid SecondSalesOrderLineId,
        Guid DeliveryNoteId, Guid FirstDeliveryLineId, Guid SecondDeliveryLineId,
        Guid FirstIssueMovementId, Guid SecondIssueMovementId, Guid InvoiceId,
        Guid FirstInvoiceLineId, Guid SecondInvoiceLineId, Guid AssetAccountId, Guid CogsAccountId,
        Guid ArControlAccountId, Guid VatOutputAccountId);

    private static async Task<Seed> SeedAsync(TestDb db)
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var firstOrderLineId = Guid.NewGuid();
        var secondOrderLineId = Guid.NewGuid();
        var noteId = Guid.NewGuid();
        var firstDeliveryLineId = Guid.NewGuid();
        var secondDeliveryLineId = Guid.NewGuid();
        var firstMovementId = Guid.NewGuid();
        var secondMovementId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var arControlAccountId = Guid.NewGuid();
        var vatOutputAccountId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var firstInvoiceLineId = Guid.NewGuid();
        var secondInvoiceLineId = Guid.NewGuid();

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Customer return source tenant", IsActive = true
        });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Customer return source company",
            FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
        });
        await seed.SaveChangesAsync();

        await using var context = db.NewContext(companyId, actorId, tenantId);
        context.GlAccounts.AddRange(
            new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = revenueAccountId, CompanyId = companyId, Code = "4000", Name = "Sales revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = arControlAccountId, CompanyId = companyId, Code = "1200", Name = "Accounts receivable", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = vatOutputAccountId, CompanyId = companyId, Code = "2200", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
        context.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = companyId, Code = "RETURN-SOURCE-CUSTOMER",
            Name = "Return source customer", Currency = "USD", IsActive = true
        });
        context.Warehouses.Add(new Warehouse
        {
            Id = warehouseId, CompanyId = companyId, Code = "RETURN-SOURCE-WH",
            Name = "Return source warehouse", IsActive = true
        });
        context.InventoryItems.Add(new InventoryItem
        {
            Id = itemId, CompanyId = companyId, Sku = "RETURN-SOURCE-ITEM",
            Name = "Return source item", AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
            ValuationMethod = ValuationMethod.AVCO, IsActive = true
        });
        context.SalesOrders.Add(new SalesOrder
        {
            Id = orderId, CompanyId = companyId, OrderNo = "SO-RETURN-SOURCE",
            CustomerId = customerId, OrderDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            Currency = "USD", Status = SalesOrderStatus.Confirmed, Total = 100m
        });
        context.SalesOrderLines.AddRange(
            new SalesOrderLine { Id = firstOrderLineId, SalesOrderId = orderId, InventoryItemId = itemId, Quantity = 5m, UnitPrice = 10m, LineTotal = 50m },
            new SalesOrderLine { Id = secondOrderLineId, SalesOrderId = orderId, InventoryItemId = itemId, Quantity = 5m, UnitPrice = 10m, LineTotal = 50m });
        await context.SaveChangesAsync();

        // The database intentionally forbids inserting lines after a delivery note is posted.
        // Persist the header as Draft, add its immutable source lines, then post it with full POD evidence.
        var deliveryNote = new DeliveryNote
        {
            Id = noteId, CompanyId = companyId, NoteNumber = "DN-RETURN-SOURCE",
            SalesOrderId = orderId, DispatchDate = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            WarehouseId = warehouseId, Status = "Draft", RecipientName = "Customer",
            SignedBy = "Customer recipient",
            SignedAt = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc),
            EvidenceReference = "POD-RETURN-SOURCE-001"
        };
        context.DeliveryNotes.Add(deliveryNote);
        await context.SaveChangesAsync();

        context.DeliveryNoteLines.AddRange(
            new DeliveryNoteLine { Id = firstDeliveryLineId, CompanyId = companyId, DeliveryNoteId = noteId, SalesOrderLineId = firstOrderLineId, InventoryItemId = itemId, Quantity = 5m, InventoryMovementId = firstMovementId },
            new DeliveryNoteLine { Id = secondDeliveryLineId, CompanyId = companyId, DeliveryNoteId = noteId, SalesOrderLineId = secondOrderLineId, InventoryItemId = itemId, Quantity = 5m, InventoryMovementId = secondMovementId });
        context.InventoryMovements.AddRange(
            new InventoryMovement
            {
                Id = firstMovementId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                MovementDate = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc),
                MovementType = MovementType.Sale, Quantity = -5m, UnitCost = 4m,
                Reference = "DN-RETURN-SOURCE-LINE-1", SalesOrderId = orderId,
                DeliveryNoteId = noteId, DeliveryNoteLineId = firstDeliveryLineId
            },
            new InventoryMovement
            {
                Id = secondMovementId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                MovementDate = new DateTime(2026, 12, 2, 1, 1, 0, DateTimeKind.Utc),
                MovementType = MovementType.Sale, Quantity = -5m, UnitCost = 4m,
                Reference = "DN-RETURN-SOURCE-LINE-2", SalesOrderId = orderId,
                DeliveryNoteId = noteId, DeliveryNoteLineId = secondDeliveryLineId
            });
        // Persist both exact issue movements and their line links while the note is Draft.
        // The posting trigger verifies this evidence before it permits the status transition.
        await context.SaveChangesAsync();

        deliveryNote.Status = "Posted";
        deliveryNote.PostedBy = actorId;
        deliveryNote.PostedAt = new DateTime(2026, 12, 2, 1, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync();

        await using (var invoiceContext = db.NewContext(companyId, actorId, tenantId))
        {
            invoiceContext.ArInvoices.Add(new ArInvoice
            {
                Id = invoiceId, CompanyId = companyId, InvoiceNo = "AR-RETURN-SOURCE",
                CustomerId = customerId,
                InvoiceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                DueDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, VatAmount = 0m,
                Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted
            });
            invoiceContext.ArInvoiceLines.AddRange(
                new ArInvoiceLine { Id = firstInvoiceLineId, ArInvoiceId = invoiceId, SalesOrderLineId = firstOrderLineId,
                    InventoryItemId = itemId, Description = "Order line one", Quantity = 5m, UnitPrice = 10m,
                    LineSubtotal = 50m, LineVat = 0m, LineTotal = 50m, GlAccountId = revenueAccountId },
                new ArInvoiceLine { Id = secondInvoiceLineId, ArInvoiceId = invoiceId, SalesOrderLineId = secondOrderLineId,
                    InventoryItemId = itemId, Description = "Order line two", Quantity = 5m, UnitPrice = 10m,
                    LineSubtotal = 50m, LineVat = 0m, LineTotal = 50m, GlAccountId = revenueAccountId });
            var order = await invoiceContext.SalesOrders.SingleAsync(x => x.Id == orderId);
            order.ArInvoiceId = invoiceId;
            order.Status = SalesOrderStatus.Invoiced;
            await invoiceContext.SaveChangesAsync();
        }

        return new Seed(tenantId, companyId, actorId, customerId, itemId, warehouseId, orderId,
            firstOrderLineId, secondOrderLineId, noteId, firstDeliveryLineId, secondDeliveryLineId,
            firstMovementId, secondMovementId, invoiceId, firstInvoiceLineId, secondInvoiceLineId,
            assetAccountId, cogsAccountId, arControlAccountId, vatOutputAccountId);
    }

    private static CustomerReturn NewReturn(Seed seed, string number) => new()
    {
        CompanyId = seed.CompanyId, ReturnNumber = number,
        SalesOrderId = seed.SalesOrderId, DeliveryNoteId = seed.DeliveryNoteId,
        CustomerId = seed.CustomerId,
        ReturnDate = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
        Reason = "Customer return source integrity test",
        Status = "Draft", PreparedBy = seed.ActorId, CreatedBy = seed.ActorId
    };

    private static CustomerReturnLine NewLine(Seed seed, Guid deliveryLineId, Guid sourceMovementId, decimal quantity, Guid? returnId = null, Guid? invoiceLineId = null) => new()
    {
        CompanyId = seed.CompanyId, CustomerReturnId = returnId ?? Guid.Empty, ArInvoiceLineId = invoiceLineId, DeliveryNoteLineId = deliveryLineId,
        InventoryItemId = seed.ItemId, SourceInventoryMovementId = sourceMovementId,
        WarehouseId = seed.WarehouseId, QuantityReturned = quantity,
        QuantityAccepted = 0m, QuantityRejected = 0m,
        InspectionStatus = "Pending", Disposition = "Quarantine",
        UnitCost = 4m, CostOfSalesReversal = 0m, CreatedBy = seed.ActorId
    };

    [PostgresFact]
    public async Task Return_line_rejects_a_source_movement_from_another_delivery_line()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);

        await using var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId);
        var header = NewReturn(seed, "CR-SOURCE-MISMATCH");
        context.CustomerReturns.Add(header);
        await context.SaveChangesAsync();
        context.CustomerReturnLines.Add(NewLine(seed, seed.FirstDeliveryLineId, seed.SecondIssueMovementId, 1m, header.Id));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.RaiseException, pg.SqlState);
    }

    [PostgresFact]
    public async Task Return_credit_quantities_cannot_exceed_accepted_return_or_invoice_line_quantity()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);
        Guid returnId;
        Guid returnLineId;

        await using (var prepare = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var header = NewReturn(seed, "CR-CREDIT-QUANTITY");
            prepare.CustomerReturns.Add(header);
            await prepare.SaveChangesAsync();
            returnId = header.Id;
            var line = NewLine(seed, seed.FirstDeliveryLineId, seed.FirstIssueMovementId, 5m);
            line.CustomerReturnId = returnId;
            line.ArInvoiceLineId = seed.FirstInvoiceLineId;
            prepare.CustomerReturnLines.Add(line);
            await prepare.SaveChangesAsync();

            header.Status = "Received";
            header.ReceivedBy = seed.ActorId;
            header.ReceivedAt = DateTime.UtcNow;
            await prepare.SaveChangesAsync();
            line.QuantityAccepted = 5m;
            line.QuantityRejected = 0m;
            line.InspectionStatus = "Accepted";
            line.Disposition = "Restock";
            line.CostOfSalesReversal = 20m;
            await prepare.SaveChangesAsync();
            header.Status = "Inspected";
            header.InspectedBy = seed.ActorId;
            header.InspectedAt = DateTime.UtcNow;
            await prepare.SaveChangesAsync();
            returnLineId = line.Id;
        }

        await using (var firstCredit = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            firstCredit.ArCreditNotes.Add(new ArCreditNote
            {
                CompanyId = seed.CompanyId, CreditNoteNo = "CN-RETURN-CREDIT-001",
                ArInvoiceId = seed.InvoiceId, CustomerId = seed.CustomerId,
                CustomerReturnId = returnId, Amount = 50m, Reason = "Accepted returned goods",
                PreparedBy = seed.ActorId, RevenueReversalAccountId = (await firstCredit.ArInvoiceLines
                    .Where(x => x.Id == seed.FirstInvoiceLineId).Select(x => x.GlAccountId).SingleAsync()),
                ArControlAccountId = seed.ArControlAccountId, CreatedBy = seed.ActorId
            });
            await firstCredit.SaveChangesAsync();
            var noteId = await firstCredit.ArCreditNotes.Where(x => x.CreditNoteNo == "CN-RETURN-CREDIT-001")
                .Select(x => x.Id).SingleAsync();
            firstCredit.ArCreditNoteLines.Add(new ArCreditNoteLine
            {
                CompanyId = seed.CompanyId, ArCreditNoteId = noteId,
                CustomerReturnLineId = returnLineId, ArInvoiceLineId = seed.FirstInvoiceLineId,
                Quantity = 5m, NetAmount = 50m, VatAmount = 0m, TotalAmount = 50m,
                CreatedBy = seed.ActorId
            });
            await firstCredit.SaveChangesAsync();
        }

        await using (var excessCredit = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var note = new ArCreditNote
            {
                CompanyId = seed.CompanyId, CreditNoteNo = "CN-RETURN-CREDIT-002",
                ArInvoiceId = seed.InvoiceId, CustomerId = seed.CustomerId,
                CustomerReturnId = returnId, Amount = 10m, Reason = "Attempted excess credit",
                PreparedBy = seed.ActorId, ArControlAccountId = seed.ArControlAccountId,
                CreatedBy = seed.ActorId
            };
            excessCredit.ArCreditNotes.Add(note);
            await excessCredit.SaveChangesAsync();
            excessCredit.ArCreditNoteLines.Add(new ArCreditNoteLine
            {
                CompanyId = seed.CompanyId, ArCreditNoteId = note.Id,
                CustomerReturnLineId = returnLineId, ArInvoiceLineId = seed.FirstInvoiceLineId,
                Quantity = 1m, NetAmount = 10m, VatAmount = 0m, TotalAmount = 10m,
                CreatedBy = seed.ActorId
            });
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => excessCredit.SaveChangesAsync());
            var pg = Assert.IsType<PostgresException>(error.InnerException);
            Assert.Equal(PostgresErrorCodes.RaiseException, pg.SqlState);
        }
    }

    [PostgresFact]
    public async Task Return_line_must_reference_the_exact_invoice_line_for_its_sales_order_line()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);

        await using var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId);
        var header = NewReturn(seed, "CR-INVOICE-LINE-MISMATCH");
        context.CustomerReturns.Add(header);
        await context.SaveChangesAsync();
        context.CustomerReturnLines.Add(NewLine(seed, seed.FirstDeliveryLineId, seed.FirstIssueMovementId, 1m, header.Id, seed.SecondInvoiceLineId));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.RaiseException, pg.SqlState);
    }

    [PostgresFact]
    public async Task Return_lifecycle_cannot_skip_receipt_and_inspection()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);

        await using var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId);
        var header = NewReturn(seed, "CR-LIFECYCLE-GUARD");
        context.CustomerReturns.Add(header);
        await context.SaveChangesAsync();

        header.Status = "Posted";
        header.PostedBy = seed.ActorId;
        header.PostedAt = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal(PostgresErrorCodes.RaiseException, pg.SqlState);
    }

    [PostgresFact]
    public async Task Cumulative_return_quantity_cannot_exceed_the_exact_original_issue_movement()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);

        await using (var first = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            first.CustomerReturns.Add(NewReturn(seed, "CR-SOURCE-FIRST"));
            await first.SaveChangesAsync();
            var headerId = await first.CustomerReturns.Where(x => x.ReturnNumber == "CR-SOURCE-FIRST")
                .Select(x => x.Id).SingleAsync();
            first.CustomerReturnLines.Add(NewLine(seed, seed.FirstDeliveryLineId, seed.FirstIssueMovementId, 4m, headerId));
            await first.SaveChangesAsync();
        }

        await using (var second = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            second.CustomerReturns.Add(NewReturn(seed, "CR-SOURCE-SECOND"));
            await second.SaveChangesAsync();
            var headerId = await second.CustomerReturns.Where(x => x.ReturnNumber == "CR-SOURCE-SECOND")
                .Select(x => x.Id).SingleAsync();
            second.CustomerReturnLines.Add(NewLine(seed, seed.FirstDeliveryLineId, seed.FirstIssueMovementId, 2m, headerId));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
            var pg = Assert.IsType<PostgresException>(error.InnerException);
            Assert.Equal(PostgresErrorCodes.RaiseException, pg.SqlState);
        }
    }

    [PostgresFact]
    public async Task Return_creation_counts_explicit_and_implicit_selections_of_the_same_issue()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);
        await using var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId);
        var audit = new AuditService(context);
        var inventory = new InventoryService(context, new GlPostingService(context, audit, new JournalControlOptions()));
        var service = new CustomerReturnService(context, inventory, audit);

        // Both selections resolve to the same issue even though one omits its ID.
        // The service must reject the combined quantity before persisting any return.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            seed.CompanyId, seed.DeliveryNoteId, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
            "Combined source quantity exceeds dispatch",
            new[]
            {
                new CustomerReturnLineInput(seed.FirstDeliveryLineId, 3m, seed.FirstInvoiceLineId,
                    SourceInventoryMovementId: seed.FirstIssueMovementId),
                new CustomerReturnLineInput(seed.FirstDeliveryLineId, 3m, seed.FirstInvoiceLineId)
            }, seed.ActorId));
        Assert.Contains("Cumulative returns across all delivery notes", error.Message);
        Assert.False(await context.CustomerReturns.AnyAsync(x => x.CompanyId == seed.CompanyId));
    }


    [PostgresFact]
    public async Task Return_credit_drafts_cannot_overcommit_the_invoice_remaining_receivable()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);
        await using (var update = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var invoice = await update.ArInvoices.SingleAsync(x => x.Id == seed.InvoiceId);
            invoice.Outstanding = 75m;
            invoice.Status = InvoiceStatus.Partial;
            await update.SaveChangesAsync();
        }

        Guid firstReturnLineId;
        Guid secondReturnLineId;
        await using (var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var audit = new AuditService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var returns = new CustomerReturnService(context, new InventoryService(context, gl), audit);

            var first = await returns.CreateAsync(seed.CompanyId, seed.DeliveryNoteId,
                new DateTime(2026, 12, 3), "First source-linked return",
                new[] { new CustomerReturnLineInput(seed.FirstDeliveryLineId, 5m,
                    SourceInventoryMovementId: seed.FirstIssueMovementId) }, seed.ActorId);
            await returns.ReceiveAsync(seed.CompanyId, first.Id, seed.ActorId);
            await returns.InspectAsync(seed.CompanyId, first.Id,
                new[] { new CustomerReturnInspectionInput(first.Lines.Single().Id, 5m, 0m, "Restock") },
                seed.ActorId);
            firstReturnLineId = first.Lines.Single().Id;

            var second = await returns.CreateAsync(seed.CompanyId, seed.DeliveryNoteId,
                new DateTime(2026, 12, 3), "Second source-linked return",
                new[] { new CustomerReturnLineInput(seed.SecondDeliveryLineId, 5m,
                    SourceInventoryMovementId: seed.SecondIssueMovementId) }, seed.ActorId);
            await returns.ReceiveAsync(seed.CompanyId, second.Id, seed.ActorId);
            await returns.InspectAsync(seed.CompanyId, second.Id,
                new[] { new CustomerReturnInspectionInput(second.Lines.Single().Id, 5m, 0m, "Restock") },
                seed.ActorId);
            secondReturnLineId = second.Lines.Single().Id;
        }

        await using (var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var audit = new AuditService(context);
            var governance = new GovernanceService(context, audit, new SettingsService(context));
            var service = new ReceivablesControlService(context,
                new GlPostingService(context, audit, new JournalControlOptions()), governance, audit);

            var firstReturnId = await context.CustomerReturnLines.Where(x => x.Id == firstReturnLineId)
                .Select(x => x.CustomerReturnId).SingleAsync();
            var firstCredit = await service.CreateCreditNoteFromReturnAsync(seed.CompanyId,
                firstReturnId, new[]
                {
                    new CustomerReturnCreditInput(firstReturnLineId, 5m)
                }, seed.ArControlAccountId, null, "Accepted goods returned", seed.ActorId);

            // A receipt or another settlement can reduce the invoice after a credit draft
            // was prepared. Approval must revalidate the total outstanding exposure.
            var invoice = await context.ArInvoices.SingleAsync(x => x.Id == seed.InvoiceId);
            invoice.Outstanding = 40m;
            invoice.Status = InvoiceStatus.Partial;
            await context.SaveChangesAsync();
            var approvalError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveCreditNoteAsync(seed.CompanyId, firstCredit.Id, seed.ActorId));
            Assert.Contains("Draft and approved credit notes", approvalError.Message);

            var secondReturnId = await context.CustomerReturnLines.Where(x => x.Id == secondReturnLineId)
                .Select(x => x.CustomerReturnId).SingleAsync();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateCreditNoteFromReturnAsync(seed.CompanyId, secondReturnId, new[]
                {
                    new CustomerReturnCreditInput(secondReturnLineId, 5m)
                }, seed.ArControlAccountId, null, "Second accepted goods return", seed.ActorId));
            Assert.Contains("draft or approved credits", error.Message);

            // Two individually valid credits may become collectively unsafe after a
            // later settlement. Posting must recheck the complete approved exposure.
            invoice = await context.ArInvoices.SingleAsync(x => x.Id == seed.InvoiceId);
            invoice.Outstanding = 100m;
            invoice.Status = InvoiceStatus.Posted;
            await context.SaveChangesAsync();
            var secondCredit = await service.CreateCreditNoteFromReturnAsync(seed.CompanyId,
                secondReturnId, new[]
                {
                    new CustomerReturnCreditInput(secondReturnLineId, 5m)
                }, seed.ArControlAccountId, null, "Second accepted goods return", seed.ActorId);
            firstCredit.Status = "Approved";
            firstCredit.ApprovedBy = seed.ActorId;
            secondCredit.Status = "Approved";
            secondCredit.ApprovedBy = seed.ActorId;
            invoice.Outstanding = 75m;
            invoice.Status = InvoiceStatus.Partial;
            await context.SaveChangesAsync();

            var postError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostCreditNoteAsync(seed.CompanyId, firstCredit.Id, seed.ActorId));
            Assert.Contains("Approved credit notes", postError.Message);
            Assert.Equal(2, await context.ArCreditNotes.CountAsync(x => x.CompanyId == seed.CompanyId));
        }
    }

    [PostgresFact]
    public async Task Customer_return_inventory_and_vat_credit_postings_reconcile_to_original_sources()
    {
        await using var db = await TestDb.CreateAsync();
        var seed = await SeedAsync(db);
        var approverId = Guid.NewGuid();

        // Give both dispatched source movements their actual posted COGS/inventory journals.
        // Customer-return posting must reverse the exact source accounts, not current item defaults.
        await using (var sourceContext = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var audit = new AuditService(sourceContext);
            var gl = new GlPostingService(sourceContext, audit, new JournalControlOptions());
            foreach (var movementId in new[] { seed.FirstIssueMovementId, seed.SecondIssueMovementId })
            {
                var sourceJournal = await gl.PostAsync(seed.CompanyId,
                    new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc), JournalSource.Inventory,
                    "Original sale inventory issue", $"SOURCE-ISSUE-{movementId:N}",
                    new[]
                    {
                        new GlLineRequest(seed.CogsAccountId, 20m, 0m, "USD", 1m, null, "Original COGS"),
                        new GlLineRequest(seed.AssetAccountId, 0m, 20m, "USD", 1m, null, "Original inventory relief")
                    }, postedBy: seed.ActorId);
                var movement = await sourceContext.InventoryMovements.SingleAsync(x => x.Id == movementId);
                movement.JournalEntryId = sourceJournal.Id;
                await sourceContext.SaveChangesAsync();
            }

            var invoice = await sourceContext.ArInvoices.SingleAsync(x => x.Id == seed.InvoiceId);
            invoice.VatAmount = 15m;
            invoice.Total = 115m;
            invoice.Outstanding = 115m;
            invoice.VatOutputAccountId = seed.VatOutputAccountId;
            var firstInvoiceLine = await sourceContext.ArInvoiceLines.SingleAsync(x => x.Id == seed.FirstInvoiceLineId);
            firstInvoiceLine.LineVat = 7.5m;
            firstInvoiceLine.LineTotal = 57.5m;
            var secondInvoiceLine = await sourceContext.ArInvoiceLines.SingleAsync(x => x.Id == seed.SecondInvoiceLineId);
            secondInvoiceLine.LineVat = 7.5m;
            secondInvoiceLine.LineTotal = 57.5m;
            var item = await sourceContext.InventoryItems.SingleAsync(x => x.Id == seed.ItemId);
            item.QuantityOnHand = 0m;
            item.AverageCost = 4m;
            await sourceContext.SaveChangesAsync();
        }

        Guid returnId;
        Guid returnLineId;
        await using (var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var audit = new AuditService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var inventory = new InventoryService(context, gl);
            var returns = new CustomerReturnService(context, inventory, audit);
            var customerReturn = await returns.CreateAsync(seed.CompanyId, seed.DeliveryNoteId,
                new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), "End-to-end customer return acceptance",
                new[]
                {
                    new CustomerReturnLineInput(seed.FirstDeliveryLineId, 5m,
                        SourceInventoryMovementId: seed.FirstIssueMovementId)
                }, seed.ActorId);
            returnId = customerReturn.Id;
            returnLineId = customerReturn.Lines.Single().Id;

            await returns.ReceiveAsync(seed.CompanyId, returnId, seed.ActorId);
            await returns.InspectAsync(seed.CompanyId, returnId,
                new[] { new CustomerReturnInspectionInput(returnLineId, 5m, 0m, "Restock", "Original goods inspected and accepted") },
                seed.ActorId);
            var postedReturn = await returns.PostInventoryAsync(seed.CompanyId, returnId, seed.ActorId);

            Assert.Equal("Posted", postedReturn.Status);
            var postedLine = Assert.Single(postedReturn.Lines);
            Assert.Equal(20m, postedLine.CostOfSalesReversal);
            Assert.NotNull(postedLine.InventoryMovementId);
            var receipt = await context.InventoryMovements.SingleAsync(x => x.Id == postedLine.InventoryMovementId);
            Assert.Equal(MovementType.CustomerReturn, receipt.MovementType);
            Assert.Equal(5m, receipt.Quantity);
            Assert.Equal(seed.FirstIssueMovementId, postedLine.SourceInventoryMovementId);
            Assert.Equal(returnId, receipt.CustomerReturnId);
            Assert.Equal(returnLineId, receipt.CustomerReturnLineId);
            Assert.NotNull(receipt.JournalEntryId);

            var item = await context.InventoryItems.SingleAsync(x => x.Id == seed.ItemId);
            Assert.Equal(5m, item.QuantityOnHand);

            var reversalLines = await context.JournalLines.Where(x => x.JournalEntryId == receipt.JournalEntryId).ToListAsync();
            Assert.Equal(2, reversalLines.Count);
            Assert.Contains(reversalLines, x => x.GlAccountId == seed.AssetAccountId && x.Debit == 20m);
            Assert.Contains(reversalLines, x => x.GlAccountId == seed.CogsAccountId && x.Credit == 20m);

            // The posting exception must not permit later changes to inspected evidence
            // or replacement of the already attached movement.
            await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CustomerReturnLines\" SET \"QuantityAccepted\" = 4 WHERE \"Id\" = {returnLineId}"));
            await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CustomerReturnLines\" SET \"InventoryMovementId\" = NULL WHERE \"Id\" = {returnLineId}"));
        }

        await using (var context = db.NewContext(seed.CompanyId, seed.ActorId, seed.TenantId))
        {
            var audit = new AuditService(context);
            var governance = new GovernanceService(context, audit, new SettingsService(context));
            var receivables = new ReceivablesControlService(context,
                new GlPostingService(context, audit, new JournalControlOptions()), governance, audit);
            var credit = await receivables.CreateCreditNoteFromReturnAsync(seed.CompanyId, returnId,
                new[] { new CustomerReturnCreditInput(returnLineId, 5m) },
                seed.ArControlAccountId, seed.VatOutputAccountId, "Accepted returned goods and VAT reversal", seed.ActorId);
            Assert.Equal(57.5m, credit.Amount);
            Assert.Equal(returnId, credit.CustomerReturnId);

            await receivables.ApproveCreditNoteAsync(seed.CompanyId, credit.Id, approverId);
            var postedCredit = await receivables.PostCreditNoteAsync(seed.CompanyId, credit.Id, Guid.NewGuid());
            Assert.Equal("Posted", postedCredit.Status);
            Assert.NotNull(postedCredit.JournalEntryId);

            var invoice = await context.ArInvoices.AsNoTracking().SingleAsync(x => x.Id == seed.InvoiceId);
            Assert.Equal(57.5m, invoice.Outstanding);
            Assert.Equal(InvoiceStatus.Partial, invoice.Status);

            var creditLines = await context.ArCreditNoteLines.Where(x => x.ArCreditNoteId == credit.Id).ToListAsync();
            var creditLine = Assert.Single(creditLines);
            Assert.Equal(returnLineId, creditLine.CustomerReturnLineId);
            Assert.Equal(seed.FirstInvoiceLineId, creditLine.ArInvoiceLineId);
            Assert.Equal(50m, creditLine.NetAmount);
            Assert.Equal(7.5m, creditLine.VatAmount);
            Assert.Equal(57.5m, creditLine.TotalAmount);

            var journal = await context.JournalEntries.SingleAsync(x => x.Id == postedCredit.JournalEntryId);
            Assert.Equal(JournalSource.AR, journal.Source);
            Assert.Equal(JournalStatus.Posted, journal.Status);
            var journalLines = await context.JournalLines.Where(x => x.JournalEntryId == journal.Id).ToListAsync();
            Assert.Equal(57.5m, journalLines.Sum(x => x.Debit));
            Assert.Equal(57.5m, journalLines.Sum(x => x.Credit));
            var revenueAccountId = await context.ArInvoiceLines
                .Where(x => x.Id == seed.FirstInvoiceLineId).Select(x => x.GlAccountId).SingleAsync();
            Assert.Contains(journalLines, x => x.GlAccountId == revenueAccountId && x.Debit == 50m);
            Assert.Contains(journalLines, x => x.GlAccountId == seed.VatOutputAccountId && x.Debit == 7.5m);
            Assert.Contains(journalLines, x => x.GlAccountId == seed.ArControlAccountId && x.Credit == 57.5m);
        }
    }


    [PostgresFact]
    public async Task Customer_return_candidates_cannot_cross_company_or_tenant_boundaries()
    {
        await using var db = await TestDb.CreateAsync();
        var source = await SeedAsync(db);
        var otherTenantId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherActorId = Guid.NewGuid();

        await using (var seedOther = db.NewContext(null))
        {
            seedOther.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = otherTenantId, Name = "Isolated customer return tenant", IsActive = true
            });
            seedOther.Companies.Add(new Company
            {
                Id = otherCompanyId, TenantId = otherTenantId,
                Name = "Isolated customer return company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            await seedOther.SaveChangesAsync();
        }

        await using var isolated = db.NewContext(otherCompanyId, otherActorId, otherTenantId);
        var audit = new AuditService(isolated);
        var gl = new GlPostingService(isolated, audit, new JournalControlOptions());
        var service = new CustomerReturnService(isolated, new InventoryService(isolated, gl), audit);

        // The delivery note exists and is posted in the source company, but must be
        // indistinguishable from a missing document in another tenant's RLS context.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetReturnCandidatesAsync(otherCompanyId, source.DeliveryNoteId));
        Assert.Equal("Delivery note not found.", error.Message);
        Assert.Empty(await isolated.CustomerReturns.ToListAsync());
        Assert.Empty(await isolated.CustomerReturnLines.ToListAsync());
    }

}
