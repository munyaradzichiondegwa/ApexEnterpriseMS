using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ApSupplierCreditLifecycleIntegrationTests
{
    private sealed record Fixture(
        Guid CompanyId, Guid SupplierId, Guid VendorId, Guid ItemId,
        Guid InventoryAccountId, Guid ExpenseAccountId, Guid GrniAccountId,
        Guid VarianceAccountId, Guid VatAccountId, Guid WhtAccountId,
        Guid ApControlAccountId, Guid PurchaseOrderId, Guid PurchaseOrderLineId,
        Guid GoodsReceiptId, Guid GoodsReceiptLineId, Guid SupplierReturnId,
        Guid OverCreditReturnId, Guid ApInvoiceId, Guid ApInvoiceLineId,
        Guid SourceJournalId, Guid TargetInvoiceId, Guid TargetJournalId,
        Guid? ProjectId, Guid? ProjectCostCentreId,
        Guid? TargetProjectId, Guid? TargetProjectCostCentreId);

    [PostgresFact]
    public async Task Active_supplier_credit_uniqueness_is_a_filtered_unique_database_model_index()
    {
        await using var db = await TestDb.CreateAsync();
        await using var context = db.NewContext(null);
        var entity = context.Model.FindEntityType(typeof(ApSupplierCreditNote));
        Assert.NotNull(entity);
        var index = entity!.GetIndexes().Single(x =>
            x.Properties.Select(property => property.Name).SequenceEqual(
                new[] { "CompanyId", "SupplierReturnId", "ApInvoiceId" }));
        Assert.True(index.IsUnique);
        Assert.Equal("\"Status\" <> 2", index.GetFilter());

        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            SELECT indexdef
            FROM pg_indexes
            WHERE schemaname = current_schema()
              AND indexname = 'IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId';
            """;
        var definition = Convert.ToString(await command.ExecuteScalarAsync());
        Assert.NotNull(definition);
        Assert.Contains("CREATE UNIQUE INDEX", definition, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WHERE (\"Status\" <> 2)", definition, StringComparison.Ordinal);
    }

    private static GlPostingService Gl(ApexErpDbContext db) =>
        new(db, new AuditService(db), new JournalControlOptions());

    private static ApService Ap(ApexErpDbContext db) => new(db, Gl(db));

    private static JournalLine Line(Guid accountId, decimal debit, decimal credit, string narrative,
        Guid? taxCodeId = null) => new()
    {
        GlAccountId = accountId,
        Debit = debit,
        Credit = credit,
        BaseDebit = debit,
        BaseCredit = credit,
        Currency = "USD",
        ExchangeRate = 1m,
        Narrative = narrative,
        TaxCodeId = taxCodeId
    };

    private static async Task<Fixture> SeedAsync(TestDb db, InvoiceStatus sourceStatus, decimal targetExchangeRate = 1m, string functionalCurrency = "USD", bool includeProject = false)
    {
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var grniAccountId = Guid.NewGuid();
        var varianceAccountId = Guid.NewGuid();
        var vatAccountId = Guid.NewGuid();
        var whtAccountId = Guid.NewGuid();
        var apControlAccountId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid();
        var purchaseOrderLineId = Guid.NewGuid();
        var goodsReceiptId = Guid.NewGuid();
        var goodsReceiptLineId = Guid.NewGuid();
        var goodsReceiptMovementId = Guid.NewGuid();
        var goodsReceiptJournalId = Guid.NewGuid();
        var supplierReturnId = Guid.NewGuid();
        var overCreditReturnId = Guid.NewGuid();
        var apInvoiceId = Guid.NewGuid();
        var apInvoiceLineId = Guid.NewGuid();
        var sourceJournalId = Guid.NewGuid();
        var sourceGrniLineId = Guid.NewGuid();
        var sourceVarianceLineId = Guid.NewGuid();
        var sourceVatLineId = Guid.NewGuid();
        var sourceWhtLineId = Guid.NewGuid();
        var sourceApLineId = Guid.NewGuid();
        var targetInvoiceId = Guid.NewGuid();
        var targetJournalId = Guid.NewGuid();
        var targetExpenseLineId = Guid.NewGuid();
        var targetApLineId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        Guid? projectId = includeProject ? Guid.NewGuid() : null;
        Guid? projectCostCentreId = includeProject ? Guid.NewGuid() : null;
        Guid? targetProjectId = includeProject ? Guid.NewGuid() : null;
        Guid? targetProjectCostCentreId = includeProject ? Guid.NewGuid() : null;
        var vatCodeId = Guid.NewGuid();
        var vatMappingId = Guid.NewGuid();
        var whtMappingId = Guid.NewGuid();
        var sourceOutstanding = sourceStatus switch
        {
            InvoiceStatus.Paid => 0m,
            InvoiceStatus.Partial => 40m,
            _ => 121m // 131 gross invoice less 10 WHT; a Posted invoice has no settlement.
        };
        var sourceInvoiceNo = "AP-SOURCE-" + companyId.ToString("N")[..8];

        await using var seed = db.NewContext(companyId);
        seed.Companies.Add(new Company
        {
            Id = companyId,
            Name = "Supplier credit lifecycle company",
            BaseCurrency = "USD",
            FunctionalCurrency = functionalCurrency
        });
        if (includeProject)
        {
            var managerRoleId = Guid.NewGuid();
            var managerId = Guid.NewGuid();
            seed.Roles.Add(new Role
            {
                Id = managerRoleId, CompanyId = companyId, Name = "Project manager",
                PermissionsJson = "[]"
            });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, RoleId = managerRoleId,
                Email = $"project-manager-{companyId:N}@example.test",
                PasswordHash = "integration-test-hash", FirstName = "Project", LastName = "Manager"
            });
            seed.CostCentres.AddRange(
                new CostCentre
                {
                    Id = projectCostCentreId!.Value, CompanyId = companyId,
                    Code = "PROJECT-CC", Name = "Source project cost centre"
                },
                new CostCentre
                {
                    Id = targetProjectCostCentreId!.Value, CompanyId = companyId,
                    Code = "TARGET-PROJECT-CC", Name = "Target project cost centre"
                });
            seed.Projects.AddRange(
                new Project
                {
                    Id = projectId!.Value, CompanyId = companyId, ProjectNo = "PROJECT-CREDIT-001",
                    Name = "Supplier credit source project", ManagerId = managerId,
                    StartDate = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    Budget = 10000m, Status = ProjectStatus.Active,
                    CostCentreId = projectCostCentreId
                },
                new Project
                {
                    Id = targetProjectId!.Value, CompanyId = companyId, ProjectNo = "PROJECT-CREDIT-TARGET-001",
                    Name = "Supplier credit target project", ManagerId = managerId,
                    StartDate = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                    Budget = 10000m, Status = ProjectStatus.Active,
                    CostCentreId = targetProjectCostCentreId
                });
        }
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId,
            CompanyId = companyId,
            Year = 2026,
            PeriodNo = 12,
            StartDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            EndDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            Status = PeriodStatus.Open
        });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Purchases", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = grniAccountId, CompanyId = companyId, Code = "2105", Name = "Goods received not invoiced", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = varianceAccountId, CompanyId = companyId, Code = "5105", Name = "Purchase price variance", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = vatAccountId, CompanyId = companyId, Code = "1400", Name = "VAT input", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = whtAccountId, CompanyId = companyId, Code = "2200", Name = "WHT payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = apControlAccountId, CompanyId = companyId, Code = "2100", Name = "Accounts payable control", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
            new GlAccount { Id = Guid.Parse("10000000-0000-0000-0000-000000000001"), CompanyId = companyId, Code = "4900", Name = "Realised FX gain", Type = GlAccountType.Income, Currency = functionalCurrency, IsActive = true, IsPostable = true },
            new GlAccount { Id = Guid.Parse("10000000-0000-0000-0000-000000000002"), CompanyId = companyId, Code = "6900", Name = "Realised FX loss", Type = GlAccountType.Expense, Currency = functionalCurrency, IsActive = true, IsPostable = true });
        seed.CompanySettings.AddRange(
            new CompanySetting { CompanyId = companyId, Key = "gl.fx.realisedGainAccountId", Value = "10000000-0000-0000-0000-000000000001" },
            new CompanySetting { CompanyId = companyId, Key = "gl.fx.realisedLossAccountId", Value = "10000000-0000-0000-0000-000000000002" });
        seed.Suppliers.Add(new Supplier
        {
            Id = supplierId, CompanyId = companyId, Code = "SUP-CREDIT",
            Name = "Supplier credit test", Currency = "USD", IsActive = true,
            WhtApplicable = true, WhtRate = 0.05m, PaymentTermsDays = 30,
            ProcurementVendorId = vendorId,
            ProcurementVendorLinkedAtUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            ProcurementVendorLinkedBy = Guid.NewGuid(),
            ProcurementVendorLinkReason = "Same legal counterparty verified for integration test.",
            ProcurementVendorLinkEvidenceReference = "TEST-SUPPLIER-CREDIT-001"
        });
        seed.Vendors.Add(new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "VEN-CREDIT",
            Name = "Supplier credit procurement vendor", Currency = "USD", IsApproved = true
        });
        seed.InventoryItems.Add(new InventoryItem
        {
            Id = itemId, CompanyId = companyId, Sku = "CREDIT-ITEM",
            Name = "Returned inventory", UnitOfMeasure = "EA",
            AssetAccountId = inventoryAccountId, CogsAccountId = expenseAccountId,
            IsActive = true, ValuationMethod = ValuationMethod.FIFO
        });
        seed.PurchaseOrders.Add(new PurchaseOrder
        {
            Id = purchaseOrderId, CompanyId = companyId, VendorId = vendorId,
            PoNo = "PO-CREDIT-001", IssueDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = PurchaseOrderStatus.Fulfilled, Currency = "USD", Total = 100m,
            ProjectId = projectId,
            Lines = new List<PurchaseOrderLine>
            {
                new()
                {
                    Id = purchaseOrderLineId, PurchaseOrderId = purchaseOrderId,
                    InventoryItemId = itemId, QuantityOrdered = 10m,
                    QuantityReceived = 10m, UnitCost = 10m, LineTotal = 100m
                }
            }
        });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = goodsReceiptJournalId, CompanyId = companyId, EntryNo = "GRN-CREDIT-JE-001",
            EntryDate = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc), PeriodId = periodId,
            Source = JournalSource.Procurement, Reference = "GRN-CREDIT-001", Status = JournalStatus.Posted
        });
        seed.InventoryMovements.Add(new InventoryMovement
        {
            Id = goodsReceiptMovementId, CompanyId = companyId, InventoryItemId = itemId,
            MovementDate = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc),
            MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 10m,
            Reference = "GRN-CREDIT-001", JournalEntryId = goodsReceiptJournalId
        });
        seed.GoodsReceipts.Add(new GoodsReceipt
        {
            Id = goodsReceiptId, CompanyId = companyId, GrnNo = "GRN-CREDIT-001",
            PurchaseOrderId = purchaseOrderId, ReceiptDate = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc),
            Lines = new List<GoodsReceiptLine>
            {
                new()
                {
                    Id = goodsReceiptLineId, GoodsReceiptId = goodsReceiptId,
                    PurchaseOrderLineId = purchaseOrderLineId, InventoryItemId = itemId,
                    QuantityReceived = 10m, UnitCost = 10m, InventoryMovementId = goodsReceiptMovementId
                }
            }
        });
        seed.TaxCodes.Add(new TaxCode
        {
            Id = vatCodeId, CompanyId = companyId, Code = "VAT15",
            Name = "VAT 15 percent", Rate = 0.15m, Type = TaxType.VAT,
            IsActive = true, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        seed.TaxAccountMappings.AddRange(
            new TaxAccountMapping
            {
                Id = vatMappingId, CompanyId = companyId, TaxType = TaxType.VAT,
                Purpose = "AP-VAT-INPUT", TaxCodeId = vatCodeId, GlAccountId = vatAccountId,
                VersionNumber = 1, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Status = TaxConfigurationStatus.Approved,
                SubmittedBy = Guid.NewGuid(), SubmittedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new TaxAccountMapping
            {
                Id = whtMappingId, CompanyId = companyId, TaxType = TaxType.WHT,
                Purpose = "AP-WHT-PAYABLE", GlAccountId = whtAccountId,
                VersionNumber = 1, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                Status = TaxConfigurationStatus.Approved,
                SubmittedBy = Guid.NewGuid(), SubmittedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });

        var sourceJournal = new JournalEntry
        {
            Id = sourceJournalId, CompanyId = companyId, EntryNo = "JE-AP-SOURCE-001",
            Description = "Original AP invoice posting", EntryDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            PeriodId = periodId, Source = JournalSource.AP, Reference = sourceInvoiceNo,
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = sourceGrniLineId, GlAccountId = grniAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m, Narrative = "GRNI clearing for purchase-order line " + purchaseOrderLineId.ToString("N"), CostCentreId = projectCostCentreId, ProjectId = projectId },
                new() { Id = sourceVarianceLineId, GlAccountId = varianceAccountId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m, Narrative = "Purchase price variance for purchase-order line " + purchaseOrderLineId.ToString("N"), CostCentreId = projectCostCentreId, ProjectId = projectId },
                new() { Id = sourceVatLineId, GlAccountId = vatAccountId, Debit = 16.5m, BaseDebit = 16.5m, Currency = "USD", ExchangeRate = 1m, Narrative = "VAT input", TaxCodeId = vatCodeId, CostCentreId = projectCostCentreId, ProjectId = projectId },
                new() { Id = sourceWhtLineId, GlAccountId = whtAccountId, Credit = 5.5m, BaseCredit = 5.5m, Currency = "USD", ExchangeRate = 1m, Narrative = "WHT withheld, payable to ZIMRA", CostCentreId = projectCostCentreId, ProjectId = projectId },
                new() { Id = sourceApLineId, GlAccountId = apControlAccountId, Credit = 121m, BaseCredit = 121m, Currency = "USD", ExchangeRate = 1m, Narrative = "AP: " + sourceInvoiceNo, CostCentreId = projectCostCentreId, ProjectId = projectId }
            }
        };
        seed.JournalEntries.Add(sourceJournal);
        seed.ApInvoices.Add(new ApInvoice
        {
            Id = apInvoiceId, CompanyId = companyId, InvoiceNo = sourceInvoiceNo,
            SupplierId = supplierId, InvoiceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            DueDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), Currency = "USD", ExchangeRate = 1m,
            Subtotal = 110m, VatAmount = 16.5m, WhtAmount = 5.5m, Total = 126.5m,
            Outstanding = sourceOutstanding, Status = InvoiceStatus.Posted, JournalEntryId = sourceJournalId,
            VatInputAccountId = vatAccountId, WhtPayableAccountId = whtAccountId,
            PurchaseOrderId = purchaseOrderId, MatchStatus = "Matched",
            ProjectId = projectId,
            Lines = new List<ApInvoiceLine>
            {
                new()
                {
                    Id = apInvoiceLineId, Description = "Inventory invoice line",
                    InventoryItemId = itemId, PurchaseOrderLineId = purchaseOrderLineId,
                    Quantity = 10m, UnitCost = 11m, TaxCodeId = vatCodeId,
                    LineSubtotal = 110m, LineVat = 16.5m, LineTotal = 126.5m,
                    GlAccountId = inventoryAccountId, CostCentreId = projectCostCentreId
                }
            }
        });
        seed.InvoiceTaxComponents.AddRange(
            new InvoiceTaxComponent
            {
                CompanyId = companyId, InvoiceKind = "AP", InvoiceId = apInvoiceId,
                InvoiceLineId = apInvoiceLineId, TaxCodeId = vatCodeId, TaxType = TaxType.VAT,
                TaxableBase = 110m, Rate = 0.15m, Amount = 16.5m, GlAccountId = vatAccountId,
                TaxAccountMappingId = vatMappingId, MappingVersionNumber = 1,
                JournalEntryId = sourceJournalId, JournalLineId = sourceVatLineId
            },
            new InvoiceTaxComponent
            {
                CompanyId = companyId, InvoiceKind = "AP", InvoiceId = apInvoiceId,
                TaxType = TaxType.WHT, TaxableBase = 110m, Rate = 0.05m, Amount = 5.5m,
                GlAccountId = whtAccountId, TaxAccountMappingId = whtMappingId,
                MappingVersionNumber = 1, JournalEntryId = sourceJournalId,
                JournalLineId = sourceWhtLineId
            });
        seed.SupplierReturns.AddRange(
            new SupplierReturn
            {
                Id = supplierReturnId, CompanyId = companyId, ReturnNumber = "SR-CREDIT-001",
                GoodsReceiptId = goodsReceiptId, PurchaseOrderId = purchaseOrderId,
                ReturnDate = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc), Reason = "Damaged invoiced stock",
                Status = "Posted", PreparedBy = Guid.NewGuid(), PostedBy = Guid.NewGuid(),
                PostedAt = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
                Lines = new List<SupplierReturnLine>
                {
                    new()
                    {
                        CompanyId = companyId, GoodsReceiptLineId = goodsReceiptLineId,
                        InventoryItemId = itemId, Quantity = 2m, UnitCost = 10m,
                        ApInvoiceLineId = apInvoiceLineId
                    }
                }
            },
            new SupplierReturn
            {
                Id = overCreditReturnId, CompanyId = companyId, ReturnNumber = "SR-CREDIT-OVER",
                GoodsReceiptId = goodsReceiptId, PurchaseOrderId = purchaseOrderId,
                ReturnDate = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Reason = "Over-credit attempt",
                Status = "Posted", PreparedBy = Guid.NewGuid(), PostedBy = Guid.NewGuid(),
                PostedAt = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc),
                Lines = new List<SupplierReturnLine>
                {
                    new()
                    {
                        CompanyId = companyId, GoodsReceiptLineId = goodsReceiptLineId,
                        InventoryItemId = itemId, Quantity = 9m, UnitCost = 10m,
                        ApInvoiceLineId = apInvoiceLineId
                    }
                }
            });
        var targetJournal = new JournalEntry
        {
            Id = targetJournalId, CompanyId = companyId, EntryNo = "JE-AP-TARGET-001",
            Description = "Target AP invoice posting", EntryDate = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
            PeriodId = periodId, Source = JournalSource.AP, Reference = "AP-TARGET-001",
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new() { Id = targetExpenseLineId, GlAccountId = expenseAccountId, Debit = 60m, BaseDebit = Math.Round(60m * targetExchangeRate, 2, MidpointRounding.AwayFromZero), Currency = "USD", ExchangeRate = targetExchangeRate, Narrative = "Purchase expense", CostCentreId = targetProjectCostCentreId, ProjectId = targetProjectId },
                new() { Id = targetApLineId, GlAccountId = apControlAccountId, Credit = 60m, BaseCredit = Math.Round(60m * targetExchangeRate, 2, MidpointRounding.AwayFromZero), Currency = "USD", ExchangeRate = targetExchangeRate, Narrative = "AP: AP-TARGET-001", CostCentreId = targetProjectCostCentreId, ProjectId = targetProjectId }
            }
        };
        seed.JournalEntries.Add(targetJournal);
        seed.ApInvoices.Add(new ApInvoice
        {
            Id = targetInvoiceId, CompanyId = companyId, InvoiceNo = "AP-TARGET-001",
            SupplierId = supplierId, InvoiceDate = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
            DueDate = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc), Currency = "USD", ExchangeRate = targetExchangeRate,
            Subtotal = 60m, Total = 60m, Outstanding = 50m,
            Status = InvoiceStatus.Partial, JournalEntryId = targetJournalId,
            MatchStatus = "NotRequired",
            ProjectId = targetProjectId,
            Lines = new List<ApInvoiceLine>
            {
                new()
                {
                    Description = "Target invoice cost", Quantity = 1m, UnitCost = 60m,
                    LineSubtotal = 60m, LineTotal = 60m, GlAccountId = expenseAccountId,
                    CostCentreId = targetProjectCostCentreId
                }
            }
        });
        // The tax-allocation constraint validates against a posted source invoice at
        // commit time. Persist the invoice and its immutable tax components first,
        // then apply the settlement state in a separate transaction.
        await seed.SaveChangesAsync();
        var seededSourceInvoice = await seed.ApInvoices.SingleAsync(x => x.Id == apInvoiceId);
        seededSourceInvoice.Status = sourceStatus;
        await seed.SaveChangesAsync();

        return new Fixture(companyId, supplierId, vendorId, itemId,
            inventoryAccountId, expenseAccountId, grniAccountId, varianceAccountId,
            vatAccountId, whtAccountId, apControlAccountId, purchaseOrderId,
            purchaseOrderLineId, goodsReceiptId, goodsReceiptLineId,
            supplierReturnId, overCreditReturnId, apInvoiceId, apInvoiceLineId,
            sourceJournalId, targetInvoiceId, targetJournalId, projectId, projectCostCentreId,
            targetProjectId, targetProjectCostCentreId);
    }

    [PostgresFact]
    public async Task Supplier_credit_note_and_reversal_preserve_project_dimensions_on_all_journal_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted, includeProject: true);
        Assert.True(f.ProjectId.HasValue);
        Assert.True(f.ProjectCostCentreId.HasValue);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);

        var source = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == f.SourceJournalId);
        Assert.All(source.Lines, line =>
        {
            Assert.Equal(f.ProjectId, line.ProjectId);
            Assert.Equal(f.ProjectCostCentreId, line.CostCentreId);
        });

        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));
        note = await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());
        var posted = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == note.JournalEntryId);
        Assert.Equal(JournalStatus.Posted, posted.Status);
        Assert.All(posted.Lines, line =>
        {
            Assert.Equal(f.ProjectId, line.ProjectId);
            Assert.Equal(f.ProjectCostCentreId, line.CostCentreId);
        });
        Assert.Contains(posted.Lines, line => line.Narrative == "VAT input reversal" && line.TaxCodeId.HasValue);
        Assert.Contains(posted.Lines, line => line.Narrative == "WHT reversal for " + note.CreditNoteNo);

        var reversed = await ap.ReverseSupplierCreditNoteAsync(f.CompanyId, note.Id,
            new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
            "Project-attributed supplier credit reversal");
        Assert.Equal(ApSupplierCreditNoteStatus.Reversed, reversed.Status);
        var reversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == reversed.ReversalJournalEntryId);
        Assert.Equal(posted.Id, reversal.ReversalOfId);
        Assert.All(reversal.Lines, line =>
        {
            Assert.Equal(f.ProjectId, line.ProjectId);
            Assert.Equal(f.ProjectCostCentreId, line.CostCentreId);
        });
    }

    [PostgresFact]
    public async Task AP_payment_reversal_restores_invoice_and_posts_opposite_project_cashbook_movement()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted);
        await using var ctx = db.NewContext(f.CompanyId);
        var bankGlAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        ctx.GlAccounts.Add(new GlAccount
        {
            Id = bankGlAccountId, CompanyId = f.CompanyId, Code = "BANK-REV-01",
            Name = "AP reversal bank", Type = GlAccountType.Asset, Currency = "USD",
            IsActive = true, IsPostable = true
        });
        ctx.BankAccounts.Add(new BankAccount
        {
            Id = bankAccountId, CompanyId = f.CompanyId, Name = "AP reversal bank",
            AccountNo = "TEST-AP-REV-01", BankName = "Test Bank", Currency = "USD",
            GlAccountId = bankGlAccountId
        });
        await ctx.SaveChangesAsync();

        var payment = await Ap(ctx).PayAndAllocateAsync(f.CompanyId, f.SupplierId,
            new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), "USD", 10m,
            PaymentMethod.BankTransfer, bankGlAccountId, f.ApControlAccountId,
            new Dictionary<Guid, decimal> { [f.TargetInvoiceId] = 10m }, bankReference: "BANK-AP-REV-001");
        Assert.Equal(40m, (await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId)).Outstanding);
        var original = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == payment.JournalEntryId);
        var projectSettlementLine = Assert.Single(original.Lines.Where(x =>
            x.Narrative == $"AP settlement invoice {f.TargetInvoiceId:N}"));
        Assert.Equal(10m, projectSettlementLine.Debit);

        var reversal = await Ap(ctx).ReversePaymentAsync(f.CompanyId, payment.Id,
            new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
            "Supplier payment returned by bank", Guid.NewGuid());
        Assert.Equal(original.Id, reversal.ReversalOfId);
        Assert.Equal(JournalStatus.Posted, reversal.Status);
        Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId)).Outstanding);
        var persistedReversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == reversal.Id);
        var reversedSettlement = Assert.Single(persistedReversal.Lines.Where(x =>
            x.Narrative.Contains($"AP settlement invoice {f.TargetInvoiceId:N}", StringComparison.Ordinal)));
        Assert.Equal(0m, reversedSettlement.Debit);
        Assert.Equal(10m, reversedSettlement.Credit);
        var bankRows = await ctx.BankTransactions.Where(x => x.CompanyId == f.CompanyId &&
            x.BankAccountId == bankAccountId).OrderBy(x => x.TransactionDate).ToListAsync();
        Assert.Equal(2, bankRows.Count);
        Assert.Equal(10m, bankRows[0].Debit);
        Assert.Equal(0m, bankRows[0].Credit);
        Assert.Equal(0m, bankRows[1].Debit);
        Assert.Equal(10m, bankRows[1].Credit);
        Assert.Equal(reversal.Id, bankRows[1].JournalEntryId);
        Assert.Equal("REV-BANK-AP-REV-001", bankRows[1].Reference);
        Assert.False(bankRows[1].IsReconciled);
    }

    [PostgresFact]
    public async Task Cross_rate_supplier_credit_application_posts_and_reverses_exact_realised_fx_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted, 1.2m, "ZWL", includeProject: true);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);
        // Seed a fully evidenced prior partial payment at a settlement rate of 1.0.
        // The target invoice is carried at 1.2, so its payment already has a realised FX gain.
        var bankGlAccountId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        const string paymentNo = "PAY-CROSS-RATE-CREDIT";
        var periodId = await ctx.AccountingPeriods.Where(x => x.CompanyId == f.CompanyId)
            .Select(x => x.Id).SingleAsync();
        ctx.GlAccounts.Add(new GlAccount
        {
            Id = bankGlAccountId, CompanyId = f.CompanyId, Code = "BANK-CROSS-01",
            Name = "Cross-rate test bank", Type = GlAccountType.Asset, Currency = "USD",
            IsActive = true, IsPostable = true
        });
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = paymentJournalId, CompanyId = f.CompanyId, EntryNo = "JE-PAY-CROSS-RATE-CREDIT",
            Description = "Prior partial AP settlement", EntryDate = new DateTime(2026, 12, 19),
            PeriodId = periodId, Source = JournalSource.AP, Reference = paymentNo,
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new()
                {
                    GlAccountId = f.ApControlAccountId, Debit = 10m, BaseDebit = 12m,
                    Currency = "USD", ExchangeRate = 1.2m,
                    Narrative = $"AP settlement invoice {f.TargetInvoiceId:N}",
                    CostCentreId = f.TargetProjectCostCentreId, ProjectId = f.TargetProjectId
                },
                new()
                {
                    GlAccountId = bankGlAccountId, Credit = 10m, BaseCredit = 10m,
                    Currency = "USD", ExchangeRate = 1m, Narrative = "Cash/bank paid out"
                },
                new()
                {
                    GlAccountId = Guid.Parse("10000000-0000-0000-0000-000000000001"),
                    Credit = 2m, BaseCredit = 2m, Currency = "ZWL", ExchangeRate = 1m,
                    Narrative = $"Realised FX gain/loss AP settlement invoice {f.TargetInvoiceId:N}",
                    CostCentreId = f.TargetProjectCostCentreId, ProjectId = f.TargetProjectId
                }
            }
        });
        var priorPayment = new ApPayment
        {
            CompanyId = f.CompanyId, PaymentNo = paymentNo, SupplierId = f.SupplierId,
            PaymentDate = new DateTime(2026, 12, 19), Currency = "USD", Amount = 10m,
            PaymentMethod = PaymentMethod.BankTransfer, JournalEntryId = paymentJournalId,
            Allocations = new List<ApPaymentAllocation>
            {
                new() { ApInvoiceId = f.TargetInvoiceId, AmountApplied = 10m }
            }
        };
        ctx.ApPayments.Add(priorPayment);
        ctx.ExchangeRates.Add(new ExchangeRate
        {
            CompanyId = f.CompanyId, FromCurrency = "USD", ToCurrency = "ZWL",
            RateDate = new DateTime(2026, 12, 20), Rate = 1.1m,
            IsManualOverride = true, RateSource = "IntegrationTest",
            SourceReference = "AP-credit-note-transaction-date",
            ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 12, 20)
        });
        await ctx.SaveChangesAsync();

        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));
        note = await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());

        var sourceInvoiceRate = await ctx.ApInvoices.Where(x => x.Id == f.ApInvoiceId)
            .Select(x => x.ExchangeRate).SingleAsync();
        Assert.Equal(1m, sourceInvoiceRate);
        Assert.Equal(1.1m, note.ExchangeRate);
        var taxCompliance = new TaxComplianceService(ctx);
        var creditDateVat = await taxCompliance.GenerateVatReturnAsync(
            f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        Assert.Equal(13.2m, creditDateVat.InputVat);
        Assert.DoesNotContain(creditDateVat.Exceptions ?? Array.Empty<string>(),
            x => x.Contains(note.CreditNoteNo, StringComparison.Ordinal));
        var creditDateWht = await taxCompliance.GenerateWhtReportAsync(
            f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31));
        var creditWhtLine = Assert.Single(creditDateWht.Lines.Where(x => x.InvoiceNo == note.CreditNoteNo));
        Assert.Equal(-22m, creditWhtLine.GrossAmount);
        Assert.Equal(-1.1m, creditWhtLine.WhtAmount);
        Assert.DoesNotContain(creditDateWht.Exceptions ?? Array.Empty<string>(),
            x => x.Contains(note.CreditNoteNo, StringComparison.Ordinal));

        var application = await ap.ApplySupplierCreditAsync(f.CompanyId, note.Id,
            f.TargetInvoiceId, 12m, new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        await ap.ValidateSupplierCreditApplicationEvidenceAsync(f.CompanyId,
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        var reference = "AP-SUPPLIER-CREDIT-APPLICATION:" + application.Id.ToString("N");
        var fxJournal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == f.CompanyId && x.Reference == reference);
        Assert.Equal(JournalSource.AP, fxJournal.Source);
        Assert.Equal(JournalStatus.Posted, fxJournal.Status);
        Assert.Equal(new DateTime(2026, 12, 21), fxJournal.EntryDate.Date);
        Assert.Equal(3, fxJournal.Lines.Count);
        var targetApClearing = Assert.Single(fxJournal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Debit > 0m));
        Assert.Equal(14.4m, targetApClearing.Debit);
        Assert.Equal(0m, targetApClearing.Credit);
        Assert.Equal(f.TargetProjectId, targetApClearing.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, targetApClearing.CostCentreId);
        var sourceApClearing = Assert.Single(fxJournal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Credit > 0m));
        Assert.Equal(13.2m, sourceApClearing.Credit);
        Assert.Equal(0m, sourceApClearing.Debit);
        Assert.Equal(f.ProjectId, sourceApClearing.ProjectId);
        Assert.Equal(f.ProjectCostCentreId, sourceApClearing.CostCentreId);
        var gain = Assert.Single(fxJournal.Lines.Where(x => x.GlAccountId != f.ApControlAccountId));
        Assert.Equal(0m, gain.Debit);
        Assert.Equal(1.2m, gain.Credit);
        Assert.Equal(f.TargetProjectId, gain.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, gain.CostCentreId);
        Assert.Equal("ZWL", gain.Currency);
        Assert.Equal(1m, gain.ExchangeRate);

        await ap.ReverseSupplierCreditApplicationAsync(f.CompanyId, application.Id,
            new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
            "Reverse cross-rate credit application");
        var reversedFx = await ctx.JournalEntries.SingleAsync(x => x.Id == fxJournal.Id);
        Assert.Equal(JournalStatus.Reversed, reversedFx.Status);
        var fxReversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.ReversalOfId == fxJournal.Id && x.Status == JournalStatus.Posted);
        Assert.Equal(fxJournal.Reference, fxReversal.Reference);
        Assert.Equal(3, fxReversal.Lines.Count);
        var targetApReversal = Assert.Single(fxReversal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Credit > 0m));
        Assert.Equal(14.4m, targetApReversal.Credit);
        Assert.Equal(f.TargetProjectId, targetApReversal.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, targetApReversal.CostCentreId);
        var sourceApReversal = Assert.Single(fxReversal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Debit > 0m));
        Assert.Equal(13.2m, sourceApReversal.Debit);
        Assert.Equal(f.ProjectId, sourceApReversal.ProjectId);
        Assert.Equal(f.ProjectCostCentreId, sourceApReversal.CostCentreId);
        var fxReversalLine = Assert.Single(fxReversal.Lines.Where(x => x.GlAccountId != f.ApControlAccountId));
        Assert.Equal(1.2m, fxReversalLine.Debit);
        Assert.Equal(f.TargetProjectId, fxReversalLine.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, fxReversalLine.CostCentreId);

        var reversedNote = await ap.ReverseSupplierCreditNoteAsync(f.CompanyId, note.Id,
            new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
            "Reverse supplier return credit");
        Assert.Equal(ApSupplierCreditNoteStatus.Reversed, reversedNote.Status);
        Assert.Equal(0m, reversedNote.CreditBalance);

        // Reversing a previously settled AP payment restores the invoice balance. A later
        // foreign-currency payment must accept that exact reversed settlement as history.
        await ap.ReversePaymentAsync(f.CompanyId, priorPayment.Id,
            new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc),
            "Prior supplier payment reversed", Guid.NewGuid());
        var priorPaymentReversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.ReversalOfId == paymentJournalId && x.Status == JournalStatus.Posted);
        var priorPaymentApReversal = Assert.Single(priorPaymentReversal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Credit == 10m));
        Assert.Equal(f.TargetProjectId, priorPaymentApReversal.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, priorPaymentApReversal.CostCentreId);
        Assert.Equal(60m, (await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId)).Outstanding);
        ctx.ExchangeRates.Add(new ExchangeRate
        {
            CompanyId = f.CompanyId, FromCurrency = "USD", ToCurrency = "ZWL",
            RateDate = new DateTime(2026, 12, 23), Rate = 1.25m,
            IsManualOverride = true, RateSource = "IntegrationTest",
            SourceReference = "AP-payment-reversal-prior-settlement",
            ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 12, 23)
        });
        ctx.BankAccounts.Add(new BankAccount
        {
            CompanyId = f.CompanyId, Name = "Cross-rate settlement bank",
            AccountNo = "TEST-CROSS-NEW", BankName = "Test Bank", Currency = "USD",
            GlAccountId = bankGlAccountId
        });
        await ctx.SaveChangesAsync();
        var laterPayment = await ap.PayAndAllocateAsync(f.CompanyId, f.SupplierId,
            new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc), "USD", 10m,
            PaymentMethod.BankTransfer, bankGlAccountId, f.ApControlAccountId,
            new Dictionary<Guid, decimal> { [f.TargetInvoiceId] = 10m },
            bankReference: "BANK-AP-CROSS-RATE-NEW");
        var laterJournal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == laterPayment.JournalEntryId);
        var laterApSettlement = Assert.Single(laterJournal.Lines.Where(x =>
            x.Narrative == $"AP settlement invoice {f.TargetInvoiceId:N}"));
        Assert.Equal(f.TargetProjectId, laterApSettlement.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, laterApSettlement.CostCentreId);
        var laterFxLoss = Assert.Single(laterJournal.Lines.Where(x =>
            x.Narrative == $"Realised FX gain/loss AP settlement invoice {f.TargetInvoiceId:N}"));
        Assert.Equal(f.TargetProjectId, laterFxLoss.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, laterFxLoss.CostCentreId);
        Assert.Equal(0.5m, laterFxLoss.Debit);
        Assert.Equal(0m, laterFxLoss.Credit);
        Assert.Equal("ZWL", laterFxLoss.Currency);
        Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId)).Outstanding);
    }

    [PostgresFact]
    public async Task Same_rate_supplier_credit_application_posts_dimension_transfer_and_reverses_it()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted, includeProject: true);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);
        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));
        note = await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());

        var targetInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
        targetInvoice.Outstanding = targetInvoice.Total - targetInvoice.WhtAmount;
        targetInvoice.Status = InvoiceStatus.Posted;
        await ctx.SaveChangesAsync();
        var application = await ap.ApplySupplierCreditAsync(f.CompanyId, note.Id,
            f.TargetInvoiceId, 10m, new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        await ap.ValidateSupplierCreditApplicationEvidenceAsync(f.CompanyId,
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        var reference = "AP-SUPPLIER-CREDIT-APPLICATION:" + application.Id.ToString("N");
        var journal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.CompanyId == f.CompanyId && x.Reference == reference);
        Assert.Equal(2, journal.Lines.Count);
        var targetLine = Assert.Single(journal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Debit == 10m));
        Assert.Equal(f.TargetProjectId, targetLine.ProjectId);
        Assert.Equal(f.TargetProjectCostCentreId, targetLine.CostCentreId);
        var sourceLine = Assert.Single(journal.Lines.Where(x =>
            x.GlAccountId == f.ApControlAccountId && x.Credit == 10m));
        Assert.Equal(f.ProjectId, sourceLine.ProjectId);
        Assert.Equal(f.ProjectCostCentreId, sourceLine.CostCentreId);

        await ap.ReverseSupplierCreditApplicationAsync(f.CompanyId, application.Id,
            new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
            "Reverse same-rate project transfer");
        var reversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.ReversalOfId == journal.Id && x.Status == JournalStatus.Posted);
        Assert.Equal(2, reversal.Lines.Count);
        Assert.Contains(reversal.Lines, x => x.GlAccountId == f.ApControlAccountId &&
            x.Credit == 10m && x.ProjectId == f.TargetProjectId &&
            x.CostCentreId == f.TargetProjectCostCentreId);
        Assert.Contains(reversal.Lines, x => x.GlAccountId == f.ApControlAccountId &&
            x.Debit == 10m && x.ProjectId == f.ProjectId &&
            x.CostCentreId == f.ProjectCostCentreId);
    }

    [PostgresFact]
    public async Task AP_ageing_and_period_close_block_cross_project_supplier_credit_application_without_settlement_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted, includeProject: true);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);
        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));
        note = await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());
        var invoice = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
        invoice.Outstanding = invoice.Total - invoice.WhtAmount;
        invoice.Status = InvoiceStatus.Posted;
        var creditNote = await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == note.Id);
        creditNote.CreditBalance -= 10m;
        invoice.Outstanding -= 10m;
        invoice.Status = InvoiceStatus.Partial;
        ctx.ApSupplierCreditApplications.Add(new ApSupplierCreditApplication
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId,
            ApSupplierCreditNoteId = note.Id, ApInvoiceId = invoice.Id,
            AppliedAmount = 10m, ApplicationDate = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc)
        });
        await ctx.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ap.GetAgeingAsync(
            f.CompanyId, new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            supplierFilter: f.SupplierId));

        var period = await ctx.AccountingPeriods.SingleAsync(x => x.CompanyId == f.CompanyId);
        ctx.PeriodCloseTasks.Add(new PeriodCloseTask
        {
            Id = Guid.NewGuid(), CompanyId = f.CompanyId, PeriodId = period.Id,
            Code = "SUPPLIER_CREDIT_NOTES_POSTED",
            Description = "Supplier credit note and application evidence",
            IsAutomatic = true, SortOrder = 1
        });
        await ctx.SaveChangesAsync();
        var close = new PeriodCloseService(ctx, new SettingsService(ctx), new AuditService(ctx), ap);
        var tasks = await close.EvaluateAsync(f.CompanyId, period.Id);
        var task = Assert.Single(tasks);
        Assert.Equal("Blocked", task.Status);
        Assert.Contains("settlement journal", task.Note ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Supplier_credit_creation_rejects_non_positive_return_quantity_without_creating_a_note()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db, InvoiceStatus.Posted);
        await using var ctx = db.NewContext(fixture.CompanyId);
        var line = await ctx.SupplierReturnLines.SingleAsync(x => x.SupplierReturnId == fixture.SupplierReturnId);
        line.Quantity = 0m;
        await ctx.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ap(ctx).CreateSupplierCreditNotesFromReturnAsync(
                fixture.CompanyId, fixture.SupplierReturnId, new DateTime(2026, 12, 20)));
        Assert.Contains("positive quantity", error.Message);
        Assert.Empty(await ctx.ApSupplierCreditNotes.Where(x =>
            x.CompanyId == fixture.CompanyId && x.SupplierReturnId == fixture.SupplierReturnId).ToListAsync());
    }

    [PostgresFact]
    public async Task Supplier_credit_creation_rejects_a_return_with_a_broken_source_grn_movement_link()
    {
        await using var db = await TestDb.CreateAsync();
        var fixture = await SeedAsync(db, InvoiceStatus.Posted);
        await using var ctx = db.NewContext(fixture.CompanyId);
        var receiptLine = await ctx.GoodsReceiptLines.SingleAsync(x => x.Id == fixture.GoodsReceiptLineId);
        var movementId = receiptLine.InventoryMovementId;
        receiptLine.InventoryMovementId = null;
        await ctx.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Ap(ctx).CreateSupplierCreditNotesFromReturnAsync(
                fixture.CompanyId, fixture.SupplierReturnId, new DateTime(2026, 12, 20)));
        Assert.Contains("source GRN lines", error.Message);
        Assert.Empty(await ctx.ApSupplierCreditNotes.Where(x =>
            x.CompanyId == fixture.CompanyId && x.SupplierReturnId == fixture.SupplierReturnId).ToListAsync());
        receiptLine.InventoryMovementId = movementId;
        await ctx.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Supplier_credit_posts_exact_vat_wht_grni_and_price_variance_then_applies_and_reverses()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Paid);
        var creditNoteId = Guid.Empty;

        // Establish the source invoice's paid state with an exact posted AP payment
        // spanning both source and target invoices, so the reconciliation test has
        // complete payment-to-invoice-to-journal evidence rather than fixture-only balances.
        await using (var paymentSeed = db.NewContext(f.CompanyId))
        {
            var sourceJournal = await paymentSeed.JournalEntries.SingleAsync(x => x.Id == f.SourceJournalId);
            var bankGlAccountId = Guid.NewGuid();
            const string paymentNo = "PAY-CREDIT-LIFECYCLE";
            var paymentJournalId = Guid.NewGuid();
            paymentSeed.GlAccounts.Add(new GlAccount
            {
                Id = bankGlAccountId, CompanyId = f.CompanyId, Code = "BANK-CR-01",
                Name = "Credit lifecycle bank", Type = GlAccountType.Asset, Currency = "USD",
                IsActive = true, IsPostable = true
            });
            paymentSeed.JournalEntries.Add(new JournalEntry
            {
                Id = paymentJournalId, CompanyId = f.CompanyId, EntryNo = "JE-AP-PAY-CREDIT-LIFECYCLE",
                Description = "Exact source and target invoice settlement",
                EntryDate = new DateTime(2026, 12, 6), PeriodId = sourceJournal.PeriodId,
                Source = JournalSource.AP, Reference = paymentNo, Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    Line(f.ApControlAccountId, 121m, 0m, $"AP settlement invoice {f.ApInvoiceId:N}"),
                    Line(f.ApControlAccountId, 10m, 0m, $"AP settlement invoice {f.TargetInvoiceId:N}"),
                    Line(bankGlAccountId, 0m, 131m, "Cash/bank paid out")
                }
            });
            paymentSeed.ApPayments.Add(new ApPayment
            {
                CompanyId = f.CompanyId, PaymentNo = paymentNo, SupplierId = f.SupplierId,
                PaymentDate = new DateTime(2026, 12, 6), Currency = "USD", Amount = 131m,
                PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = paymentJournalId,
                Allocations = new List<ApPaymentAllocation>
                {
                    new() { ApInvoiceId = f.ApInvoiceId, AmountApplied = 121m },
                    new() { ApInvoiceId = f.TargetInvoiceId, AmountApplied = 10m }
                }
            });
            await paymentSeed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(f.CompanyId))
        {
            var ap = Ap(ctx);
            var notes = await ap.CreateSupplierCreditNotesFromReturnAsync(
                f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc));
            var note = Assert.Single(notes);
            creditNoteId = note.Id;

            Assert.Equal(22m, note.Subtotal);
            Assert.Equal(3.3m, note.VatAmount);
            Assert.Equal(1.1m, note.WhtAmount);
            Assert.Equal(25.3m, note.Total);
            Assert.Equal(24.2m, note.SupplierCreditAmount);
            Assert.Equal(24.2m, note.CreditBalance);
            Assert.Equal(20m, Assert.Single(note.Lines).GrniAmount);
            Assert.Equal(2m, Assert.Single(note.Lines).PriceVarianceAmount);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(
                    f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(
                    f.CompanyId, f.OverCreditReturnId, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc)));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateSupplierCreditNotesFromReturnAsync(
                    Guid.NewGuid(), f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));

            note = await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());
            Assert.Equal(ApSupplierCreditNoteStatus.Posted, note.Status);
            Assert.True(note.JournalEntryId.HasValue);

            var journal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Id == note.JournalEntryId.Value);
            Assert.Equal(JournalStatus.Posted, journal.Status);
            var reconciliationSettings = new SettingsService(ctx);
            await reconciliationSettings.SetAsync(f.CompanyId, "recon.ap.accounts",
                f.ApControlAccountId.ToString(), null);
            var reconciliation = new ReconciliationService(ctx, Gl(ctx), null!,
                reconciliationSettings, new AuditService(ctx));
            var postedCreditReconciliation = await reconciliation.RunAsync(f.CompanyId, "AP",
                new DateTime(2026, 12, 10), Guid.NewGuid());
            Assert.Equal("Reconciled", postedCreditReconciliation.Status);
            Assert.Equal(0m, postedCreditReconciliation.Difference);
            Assert.Equal(25.3m, journal.Lines.Sum(x => x.Debit));
            Assert.Equal(25.3m, journal.Lines.Sum(x => x.Credit));

            // A non-posted direct reversal sibling is still conflicting lifecycle evidence.
            // Supplier-credit application must not silently ignore it just because the
            // payment journal itself still carries Posted status.
            var paymentJournalId = await ctx.JournalEntries.Where(x =>
                x.CompanyId == f.CompanyId && x.Reference == "PAY-CREDIT-LIFECYCLE")
                .Select(x => x.Id).SingleAsync();
            await using (var draftReversalContext = db.NewContext(f.CompanyId))
            {
                var paymentJournal = await draftReversalContext.JournalEntries.SingleAsync(x =>
                    x.Id == paymentJournalId);
                var draftReversal = new JournalEntry
                {
                    CompanyId = f.CompanyId, PeriodId = paymentJournal.PeriodId,
                    EntryNo = "JE-DRAFT-REV-" + Guid.NewGuid().ToString("N")[..8],
                    Description = "Unposted duplicate payment reversal",
                    EntryDate = new DateTime(2026, 12, 7), Source = JournalSource.AP,
                    Reference = paymentJournal.Reference, Status = JournalStatus.Draft,
                    ReversalOfId = paymentJournal.Id
                };
                draftReversalContext.JournalEntries.Add(draftReversal);
                await draftReversalContext.SaveChangesAsync();

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ap.ApplySupplierCreditAsync(f.CompanyId, note.Id, f.TargetInvoiceId, 12m,
                        new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid()));

                draftReversalContext.JournalEntries.Remove(draftReversal);
                await draftReversalContext.SaveChangesAsync();
            }

            Assert.Equal(24.2m, note.CreditBalance);
            Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId)).Outstanding);
            Assert.Equal(24.2m, journal.Lines.Where(x => x.GlAccountId == f.ApControlAccountId).Sum(x => x.Debit));
            Assert.Equal(1.1m, journal.Lines.Where(x => x.GlAccountId == f.WhtAccountId).Sum(x => x.Debit));
            Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == f.GrniAccountId).Sum(x => x.Credit));
            Assert.Equal(2m, journal.Lines.Where(x => x.GlAccountId == f.VarianceAccountId).Sum(x => x.Credit));
            Assert.Equal(3.3m, journal.Lines.Where(x => x.GlAccountId == f.VatAccountId).Sum(x => x.Credit));

            var taxCompliance = new TaxComplianceService(ctx);
            var creditDateVat = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 10));
            Assert.Equal(13.2m, creditDateVat.InputVat);
            Assert.Empty(creditDateVat.Exceptions ?? Array.Empty<string>());

            // A source AP invoice with a stray direct reversal sibling cannot support
            // a supplier credit note, even when its invoice and credit-note journals
            // still carry Posted status. The original invoice-date tax movement remains.
            var sourceInvoiceReference = await ctx.ApInvoices.Where(x => x.Id == f.ApInvoiceId)
                .Select(x => x.InvoiceNo).SingleAsync();
            var sourceInvoiceDraftReversal = new JournalEntry
            {
                CompanyId = f.CompanyId, PeriodId = journal.PeriodId,
                EntryNo = "JE-SOURCE-INVOICE-DRAFT-REV-" + Guid.NewGuid().ToString("N")[..8],
                Description = "Unlinked source invoice reversal sibling",
                EntryDate = new DateTime(2026, 12, 11), Source = JournalSource.AP,
                Reference = sourceInvoiceReference,
                Status = JournalStatus.Draft, ReversalOfId = f.SourceJournalId
            };
            ctx.JournalEntries.Add(sourceInvoiceDraftReversal);
            await ctx.SaveChangesAsync();
            var creditWithInvalidSourceInvoice = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 10));
            Assert.Equal(16.5m, creditWithInvalidSourceInvoice.InputVat);
            Assert.Contains(creditWithInvalidSourceInvoice.Exceptions ?? Array.Empty<string>(),
                x => x.Contains(note.CreditNoteNo, StringComparison.Ordinal));
            ctx.JournalEntries.Remove(sourceInvoiceDraftReversal);
            await ctx.SaveChangesAsync();

            // An unlinked draft reversal sibling is still conflicting lifecycle evidence.
            // Tax reporting must retain the original dated movement but expose the bad chain.
            var strayDraftReversal = new JournalEntry
            {
                CompanyId = f.CompanyId, PeriodId = journal.PeriodId,
                EntryNo = "JE-SUPPLIER-CREDIT-DRAFT-REV-" + Guid.NewGuid().ToString("N")[..8],
                Description = "Unlinked draft reversal sibling",
                EntryDate = new DateTime(2026, 12, 11), Source = JournalSource.AP,
                Reference = journal.Reference, Status = JournalStatus.Draft,
                ReversalOfId = journal.Id
            };
            ctx.JournalEntries.Add(strayDraftReversal);
            await ctx.SaveChangesAsync();
            var creditDateWithUnlinkedReversal = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 10));
            Assert.Equal(13.2m, creditDateWithUnlinkedReversal.InputVat);
            Assert.Contains(creditDateWithUnlinkedReversal.Exceptions ?? Array.Empty<string>(),
                x => x.Contains("unlinked reversal sibling", StringComparison.OrdinalIgnoreCase));
            ctx.JournalEntries.Remove(strayDraftReversal);
            await ctx.SaveChangesAsync();

            // A stray reversal pointer must not erase an otherwise valid, still-posted
            // supplier credit note from the tax period. The bad link is reported.
            note.ReversalJournalEntryId = f.TargetJournalId;
            await ctx.SaveChangesAsync();
            var creditDateWithInvalidReversal = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 10));
            Assert.Equal(13.2m, creditDateWithInvalidReversal.InputVat);
            Assert.Contains(creditDateWithInvalidReversal.Exceptions ?? Array.Empty<string>(),
                x => x.Contains("invalid reversal link", StringComparison.OrdinalIgnoreCase));
            note.ReversalJournalEntryId = null;
            await ctx.SaveChangesAsync();

            var creditDateWht = await taxCompliance.GenerateWhtReportAsync(
                f.CompanyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 10));
            var creditWhtLine = Assert.Single(creditDateWht.Lines.Where(x => x.InvoiceNo == note.CreditNoteNo));
            Assert.Equal(-22m, creditWhtLine.GrossAmount);
            Assert.Equal(-1.1m, creditWhtLine.WhtAmount);

            // A posted AP invoice journal is not proof that it belongs to a supplier
            // credit note. A forged note linked to the source invoice journal must not
            // create an AP subledger credit or reduce the target invoice balance.
            var forgedCreditId = Guid.NewGuid();
            ctx.ApSupplierCreditNotes.Add(new ApSupplierCreditNote
            {
                Id = forgedCreditId, CompanyId = f.CompanyId,
                CreditNoteNo = "SCN-FORGED-JOURNAL", SupplierId = f.SupplierId,
                SupplierReturnId = f.SupplierReturnId, ApInvoiceId = f.ApInvoiceId,
                CreditNoteDate = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 5m, Total = 5m,
                SupplierCreditAmount = 5m, CreditBalance = 5m,
                ApControlAccountId = f.ApControlAccountId,
                JournalEntryId = f.SourceJournalId, Status = ApSupplierCreditNoteStatus.Posted
            });
            // The database also prevents a second active credit for the same return/invoice.
            // Preserve that guard rather than bypassing it to construct an impossible fixture.
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
            ctx.Entry(ctx.ApSupplierCreditNotes.Local.Single(x => x.Id == forgedCreditId)).State = EntityState.Detached;
            Assert.Equal(50m, (await ctx.ApInvoices.SingleAsync(x =>
                x.Id == f.TargetInvoiceId)).Outstanding);

            var orphanPayment = new ApPayment
            {
                CompanyId = f.CompanyId, PaymentNo = "PAY-ORPHAN-" + Guid.NewGuid().ToString("N")[..8],
                SupplierId = f.SupplierId, PaymentDate = new DateTime(2026, 12, 7),
                Currency = "USD", Amount = 1m, PaymentMethod = PaymentMethod.BankTransfer,
                Allocations = new List<ApPaymentAllocation>
                {
                    new() { ApInvoiceId = f.TargetInvoiceId, AmountApplied = 1m }
                }
            };
            ctx.ApPayments.Add(orphanPayment);
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ApplySupplierCreditAsync(f.CompanyId, note.Id, f.TargetInvoiceId, 12m,
                    new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid()));
            ctx.ApPayments.Remove(orphanPayment);
            await ctx.SaveChangesAsync();

            var targetBeforeApplication = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
            targetBeforeApplication.Outstanding = 49m;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ApplySupplierCreditAsync(f.CompanyId, note.Id, f.TargetInvoiceId, 12m,
                    new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid()));
            targetBeforeApplication.Outstanding = 50m;
            await ctx.SaveChangesAsync();

            var application = await ap.ApplySupplierCreditAsync(f.CompanyId, note.Id,
                f.TargetInvoiceId, 12m, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
            Assert.Equal(12m, application.AppliedAmount);
            var appliedNote = await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == note.Id);
            var appliedInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
            Assert.Equal(12.2m, appliedNote.CreditBalance);
            Assert.Equal(38m, appliedInvoice.Outstanding);
            Assert.Equal(InvoiceStatus.Partial, appliedInvoice.Status);
            var appliedCreditReconciliation = await reconciliation.RunAsync(f.CompanyId, "AP",
                new DateTime(2026, 12, 11), Guid.NewGuid());
            Assert.Equal("Reconciled", appliedCreditReconciliation.Status);
            Assert.Equal(0m, appliedCreditReconciliation.Difference);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseSupplierCreditNoteAsync(f.CompanyId, note.Id,
                    new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(), "Applications still active"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseInvoiceAsync(f.CompanyId, f.TargetInvoiceId,
                    new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
                    "Target invoice still has an active supplier credit application", Guid.NewGuid()));

            appliedInvoice.Outstanding = 37m;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.ReverseSupplierCreditApplicationAsync(f.CompanyId, application.Id,
                    new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
                    "Reject stale target invoice balance"));
            appliedInvoice.Outstanding = 38m;
            await ctx.SaveChangesAsync();

            await ap.ReverseSupplierCreditApplicationAsync(f.CompanyId, application.Id,
                new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(), "Restore invoice and credit balances");
            var restoredNote = await ctx.ApSupplierCreditNotes.SingleAsync(x => x.Id == note.Id);
            var restoredInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
            Assert.Equal(24.2m, restoredNote.CreditBalance);
            Assert.Equal(50m, restoredInvoice.Outstanding);
            Assert.Equal(InvoiceStatus.Partial, restoredInvoice.Status);

            var reversed = await ap.ReverseSupplierCreditNoteAsync(f.CompanyId, note.Id,
                new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(), "Return credit was entered in error");
            Assert.Equal(ApSupplierCreditNoteStatus.Reversed, reversed.Status);
            Assert.Equal(0m, reversed.CreditBalance);
            Assert.True(reversed.ReversalJournalEntryId.HasValue);

            var ageingBeforeCreditReversal = new List<(string DocumentNo, decimal Amount)>();
            await ap.GetAgeingAsync(f.CompanyId, new DateTime(2026, 12, 12),
                onDocument: (documentNo, _, amount) => ageingBeforeCreditReversal.Add((documentNo, amount)));
            Assert.Contains(ageingBeforeCreditReversal,
                x => x.DocumentNo == note.CreditNoteNo && x.Amount == -24.2m);

            var ageingAfterCreditReversal = new List<(string DocumentNo, decimal Amount)>();
            await ap.GetAgeingAsync(f.CompanyId, new DateTime(2026, 12, 31),
                onDocument: (documentNo, _, amount) => ageingAfterCreditReversal.Add((documentNo, amount)));
            Assert.DoesNotContain(ageingAfterCreditReversal, x => x.DocumentNo == note.CreditNoteNo);

            var exactCreditReversalId = reversed.ReversalJournalEntryId.Value;
            reversed.ReversalJournalEntryId = f.TargetJournalId;
            await ctx.SaveChangesAsync();
            var invalidCreditReversalAgeing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.GetAgeingAsync(f.CompanyId, new DateTime(2026, 12, 31)));
            Assert.Contains("supplier-credit reversal", invalidCreditReversalAgeing.Message,
                StringComparison.OrdinalIgnoreCase);
            reversed.ReversalJournalEntryId = exactCreditReversalId;
            await ctx.SaveChangesAsync();

            var reversedCreditReconciliation = await reconciliation.RunAsync(f.CompanyId, "AP",
                new DateTime(2026, 12, 13), Guid.NewGuid());
            Assert.Equal("Reconciled", reversedCreditReconciliation.Status);
            Assert.Equal(0m, reversedCreditReconciliation.Difference);

            var exactNoteReversedAt = note.ReversedAtUtc!.Value;
            note.ReversedAtUtc = new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc);
            await ctx.SaveChangesAsync();
            var mismatchedReversalDateVat = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 13), new DateTime(2026, 12, 13));
            Assert.Equal(0m, mismatchedReversalDateVat.InputVat);
            Assert.Contains(mismatchedReversalDateVat.Exceptions ?? Array.Empty<string>(),
                x => x.Contains(note.CreditNoteNo, StringComparison.Ordinal));
            note.ReversedAtUtc = exactNoteReversedAt;
            await ctx.SaveChangesAsync();

            var reversalDateVat = await taxCompliance.GenerateVatReturnAsync(
                f.CompanyId, new DateTime(2026, 12, 13), new DateTime(2026, 12, 13));
            Assert.Equal(3.3m, reversalDateVat.InputVat);
            Assert.Empty(reversalDateVat.Exceptions ?? Array.Empty<string>());
            var reversalDateWht = await taxCompliance.GenerateWhtReportAsync(
                f.CompanyId, new DateTime(2026, 12, 13), new DateTime(2026, 12, 13));
            var creditWhtReversal = Assert.Single(reversalDateWht.Lines.Where(x =>
                x.InvoiceNo == note.CreditNoteNo && x.IsReversal));
            Assert.Equal(22m, creditWhtReversal.GrossAmount);
            Assert.Equal(1.1m, creditWhtReversal.WhtAmount);
        }

        await using var verify = db.NewContext(f.CompanyId);
        var source = await verify.ApInvoices.SingleAsync(x => x.Id == f.ApInvoiceId);
        Assert.Equal(InvoiceStatus.Paid, source.Status);
        Assert.Equal(0m, source.Outstanding);
        Assert.Equal(f.SourceJournalId, source.JournalEntryId);
        Assert.Equal(0, await verify.JournalEntries.CountAsync(x =>
            x.CompanyId == f.CompanyId && x.ReversalOfId == f.SourceJournalId));
        var credit = await verify.ApSupplierCreditNotes.Include(x => x.Lines)
            .SingleAsync(x => x.Id == creditNoteId);
        Assert.Equal(ApSupplierCreditNoteStatus.Reversed, credit.Status);
        var original = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == credit.JournalEntryId);
        var reversal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == credit.ReversalJournalEntryId);
        Assert.Equal(original.Id, reversal.ReversalOfId);
        Assert.Equal(original.Lines.Sum(x => x.Debit), reversal.Lines.Sum(x => x.Credit));
        Assert.Equal(original.Lines.Sum(x => x.Credit), reversal.Lines.Sum(x => x.Debit));
    }

    [PostgresFact]
    public async Task AP_invoice_reversal_cannot_be_backdated_before_a_linked_supplier_credit_note_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);

        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
        await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());
        await ap.ReverseSupplierCreditNoteAsync(f.CompanyId, note.Id,
            new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(), "Reverse supplier credit note before invoice correction");

        var chronologyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ap.ReverseInvoiceAsync(f.CompanyId, f.ApInvoiceId, new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
                "Backdated source invoice reversal", Guid.NewGuid()));
        Assert.Contains("cannot precede the reversal date", chronologyError.Message, StringComparison.OrdinalIgnoreCase);

        var reversedInvoice = await ap.ReverseInvoiceAsync(f.CompanyId, f.ApInvoiceId,
            new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), "Reverse source invoice after credit note reversal", Guid.NewGuid());
        Assert.Equal(InvoiceStatus.Cancelled, reversedInvoice.Status);
        var invoiceReversalJournal = await ctx.JournalEntries.SingleAsync(x =>
            x.Id == reversedInvoice.ReversalJournalEntryId);
        Assert.Equal(new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), invoiceReversalJournal.EntryDate.Date);
    }

    [PostgresFact]
    public async Task AP_target_invoice_reversal_cannot_be_backdated_before_a_credit_application_reversal()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Posted);
        await using var ctx = db.NewContext(f.CompanyId);
        var ap = Ap(ctx);

        // This chronology scenario has no supplier payment; use the fully outstanding
        // posted target invoice rather than the shared fixture's deliberately partial balance.
        var targetInvoice = await ctx.ApInvoices.SingleAsync(x => x.Id == f.TargetInvoiceId);
        targetInvoice.Outstanding = targetInvoice.Total - targetInvoice.WhtAmount;
        targetInvoice.Status = InvoiceStatus.Posted;
        await ctx.SaveChangesAsync();

        var note = Assert.Single(await ap.CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
        await ap.PostSupplierCreditNoteAsync(f.CompanyId, note.Id, Guid.NewGuid());
        var application = await ap.ApplySupplierCreditAsync(f.CompanyId, note.Id,
            f.TargetInvoiceId, 10m, new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        await ap.ReverseSupplierCreditApplicationAsync(f.CompanyId, application.Id,
            new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc), Guid.NewGuid(),
            "Reverse application before target invoice correction");

        var chronologyError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ap.ReverseInvoiceAsync(f.CompanyId, f.TargetInvoiceId,
                new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc),
                "Backdated target invoice reversal", Guid.NewGuid()));
        Assert.Contains("cannot precede the reversal date of a linked supplier credit application",
            chronologyError.Message, StringComparison.OrdinalIgnoreCase);

        var reversedInvoice = await ap.ReverseInvoiceAsync(f.CompanyId, f.TargetInvoiceId,
            new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc),
            "Reverse target invoice after application reversal", Guid.NewGuid());
        Assert.Equal(InvoiceStatus.Cancelled, reversedInvoice.Status);
    }

    [PostgresFact]
    public async Task Supplier_credit_creation_accepts_partially_settled_source_invoice()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Partial);
        await using var ctx = db.NewContext(f.CompanyId);
        var note = Assert.Single(await Ap(ctx).CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(24.2m, note.SupplierCreditAmount);
        Assert.Equal(InvoiceStatus.Partial,
            (await ctx.ApInvoices.SingleAsync(x => x.Id == f.ApInvoiceId)).Status);
    }

    [PostgresFact]
    public async Task Concurrent_creation_for_one_supplier_return_creates_only_one_active_credit_note()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Paid);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var ctx = db.NewContext(f.CompanyId);
            try
            {
                var notes = await Ap(ctx).CreateSupplierCreditNotesFromReturnAsync(
                    f.CompanyId, f.SupplierReturnId, new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc));
                return notes.Count == 1;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }));
        Assert.Single(results.Where(x => x));
        Assert.Single(results.Where(x => !x));
        await using var verify = db.NewContext(f.CompanyId);
        Assert.Equal(1, await verify.ApSupplierCreditNotes.CountAsync(x =>
            x.CompanyId == f.CompanyId && x.SupplierReturnId == f.SupplierReturnId &&
            x.Status != ApSupplierCreditNoteStatus.Reversed));
    }

    [PostgresFact]
    public async Task Period_close_blocks_draft_supplier_credits_unresolved_bank_statements_and_missing_fx_rates()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db, InvoiceStatus.Paid);
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var foreignMonetaryAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var fxJournalId = Guid.NewGuid();

        await using var ctx = db.NewContext(f.CompanyId);
        var period = await ctx.AccountingPeriods.SingleAsync(x =>
            x.CompanyId == f.CompanyId && x.Year == 2026 && x.PeriodNo == 12);

        var draftNote = Assert.Single(await Ap(ctx).CreateSupplierCreditNotesFromReturnAsync(
            f.CompanyId, f.SupplierReturnId,
            new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(ApSupplierCreditNoteStatus.Draft, draftNote.Status);
        ctx.GlAccounts.AddRange(
            new GlAccount
            {
                Id = bankGlAccountId, CompanyId = f.CompanyId, Code = "1015",
                Name = "EUR operating bank", Type = GlAccountType.Asset, Currency = "EUR",
                IsActive = true, IsPostable = true, IsBankAccount = true
            },
            new GlAccount
            {
                Id = foreignMonetaryAccountId, CompanyId = f.CompanyId, Code = "1215",
                Name = "EUR monetary receivable", Type = GlAccountType.Asset, Currency = "EUR",
                IsActive = true, IsPostable = true, IsMonetary = true
            },
            new GlAccount
            {
                Id = offsetAccountId, CompanyId = f.CompanyId, Code = "4115",
                Name = "FX test offset", Type = GlAccountType.Income, Currency = "USD",
                IsActive = true, IsPostable = true
            });
        ctx.BankAccounts.Add(new BankAccount
        {
            Id = bankAccountId, CompanyId = f.CompanyId, Name = "EUR operating bank",
            AccountNo = "BANK-EUR-CLOSE-001", BankName = "Test Bank",
            Currency = "EUR", GlAccountId = bankGlAccountId
        });
        ctx.BankStatementImportBatches.Add(new BankStatementImportBatch
        {
            CompanyId = f.CompanyId, BankAccountId = bankAccountId,
            SourceInstitution = "Test Bank", SourceAccountReference = "BANK-EUR-CLOSE-001",
            StatementReference = "STMT-EUR-CLOSE-001",
            PeriodStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            PeriodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            OpeningBalance = 0m, ClosingBalance = 0m, TotalDebits = 0m, TotalCredits = 0m,
            TransactionCount = 0, OriginalFileName = "statement.csv", MediaType = "text/csv",
            ParserVersion = "test", Sha256 = new string('a', 64), ByteLength = 3,
            OriginalBytes = new byte[] { 1, 2, 3 }, UploadedBy = Guid.NewGuid(),
            UploadedAt = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc),
            Status = BankStatementImportStatus.PendingAuthentication
        });
        ctx.JournalEntries.Add(new JournalEntry
        {
            Id = fxJournalId, CompanyId = f.CompanyId, PeriodId = period.Id,
            EntryNo = "FX-CLOSE-MISSING-RATE-001",
            EntryDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            Source = JournalSource.Manual, Reference = "EUR-OPEN-RECEIVABLE",
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new()
                {
                    GlAccountId = foreignMonetaryAccountId, Debit = 100m, BaseDebit = 100m,
                    Currency = "EUR", ExchangeRate = 1m
                },
                new()
                {
                    GlAccountId = offsetAccountId, Credit = 100m, BaseCredit = 100m,
                    Currency = "EUR", ExchangeRate = 1m
                }
            }
        });
        await ctx.SaveChangesAsync();

        var close = new PeriodCloseService(ctx, new SettingsService(ctx), new AuditService(ctx));
        var tasks = await close.EnsureChecklistAsync(f.CompanyId, period.Id);

        var supplierCredits = tasks.Single(x => x.Code == "SUPPLIER_CREDIT_NOTES_POSTED");
        Assert.Equal("Blocked", supplierCredits.Status);
        Assert.Contains("remain Draft", supplierCredits.Note);
        var bankStatements = tasks.Single(x => x.Code == "BANK_STATEMENTS_RESOLVED");
        Assert.Equal("Blocked", bankStatements.Status);
        Assert.Contains("unauthenticated or uncertified", bankStatements.Note);
        var fx = tasks.Single(x => x.Code == "FX_REVALUATION_COMPLETE");
        Assert.Equal("Blocked", fx.Status);
        Assert.Contains("Missing period-end exchange rates", fx.Note);
        await Assert.ThrowsAsync<InvalidOperationException>(() => close.WaiveAsync(
            f.CompanyId, fx.Id, Guid.NewGuid(),
            "Foreign currency balances have not been revalued at the required period-end rate."));
    }
}
