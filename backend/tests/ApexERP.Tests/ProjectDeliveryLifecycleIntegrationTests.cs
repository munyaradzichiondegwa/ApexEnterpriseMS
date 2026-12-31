using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectDeliveryLifecycleIntegrationTests
{
    [PostgresFact]
    public async Task Approved_project_milestone_bills_through_AR_with_project_tagged_revenue()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var category = new[]
        {
            (Id: Guid.NewGuid(), Code: "1100", Name: "Accounts receivable", Type: GlAccountType.Asset),
            (Id: Guid.NewGuid(), Code: "2100", Name: "VAT control", Type: GlAccountType.Liability),
            (Id: Guid.NewGuid(), Code: "2200", Name: "VAT output", Type: GlAccountType.Liability),
            (Id: Guid.NewGuid(), Code: "4100", Name: "Project revenue", Type: GlAccountType.Income)
        };
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Milestone billing company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "C-MILESTONE",
                Name = "Milestone customer", Currency = "USD", CreditLimit = 10000m, IsActive = true
            });
            foreach (var account in category)
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = account.Id, CompanyId = companyId, Code = account.Code, Name = account.Name,
                    Type = account.Type, Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-MILESTONE",
                Name = "Milestone billing project", ClientId = customerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                Budget = 10000m, Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        Guid milestoneId;
        await using (var ctx = db.NewContext(companyId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var ar = new ArService(ctx, gl);
            var service = new ProjectService(ctx, gl, ar);
            var milestone = await service.CreateMilestoneAsync(companyId, projectId,
                "Design acceptance", "Approved design deliverables", new DateTime(2026, 12, 15),
                2500m, "USD", 1m, category[3].Id, category[0].Id, category[1].Id,
                category[2].Id, null, Guid.NewGuid());
            milestoneId = milestone.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveMilestoneAsync(companyId, milestoneId, milestone.PreparedBy));
            await service.ApproveMilestoneAsync(companyId, milestoneId, Guid.NewGuid());
            milestone = await service.BillMilestoneAsync(companyId, milestoneId, Guid.NewGuid());
            Assert.Equal("Billed", milestone.Status);
            Assert.NotNull(milestone.InvoiceId);
        }

        await using var verify = db.NewContext(companyId);
        var savedMilestone = await verify.ProjectMilestones.SingleAsync(x => x.Id == milestoneId);
        var invoice = await verify.ArInvoices.Include(x => x.Lines)
            .SingleAsync(x => x.Id == savedMilestone.InvoiceId);
        Assert.Equal(InvoiceStatus.Posted, invoice.Status);
        Assert.Equal(projectId, invoice.Lines.Single().ProjectId);
        var journal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == invoice.JournalEntryId);
        Assert.Contains(journal.Lines, x => x.ProjectId == projectId && x.GlAccountId == category[3].Id);
        Assert.Equal(2500m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(2500m, journal.Lines.Sum(x => x.Credit));
    }

    [PostgresFact]
    public async Task Resource_plan_cost_journal_and_three_party_project_closeout_are_controlled()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var timesheetId = Guid.NewGuid();
        var materialItemId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var vendorInvoiceId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var materialMovementId = Guid.NewGuid();
        var supplierReturnMovementId = Guid.NewGuid();
        var purchaseOrderId = Guid.NewGuid();
        var purchaseOrderLineId = Guid.NewGuid();
        var goodsReceiptId = Guid.NewGuid();
        var goodsReceiptLineId = Guid.NewGuid();
        var goodsReceiptMovementId = Guid.NewGuid();
        var goodsReceiptJournalId = Guid.NewGuid();
        var supplierReturnId = Guid.NewGuid();
        var supplierReturnLineId = Guid.NewGuid();
        var debitAccountId = Guid.NewGuid();
        var creditAccountId = Guid.NewGuid();
        var preparedBy = Guid.NewGuid();
        var approvedBy = Guid.NewGuid();
        var completedBy = Guid.NewGuid();
        var journalPoster = Guid.NewGuid();
        var closeoutPreparer = Guid.NewGuid();
        var closeoutApprover = Guid.NewGuid();
        var closer = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project delivery tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Project delivery company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "delivery-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Delivery", LastName = "Manager"
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "PROJ-EMP-01",
                FirstName = "Project", LastName = "Engineer", StartDate = new DateTime(2026, 1, 1),
                BasicSalary = 1000m
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-PROJ",
                Name = "Project donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-PROJ-001",
                Title = "Grant-funded project", DonorCustomerId = donorId,
                AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-DELIVERY",
                Name = "Project delivery lifecycle", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                Budget = 1000m, Status = ProjectStatus.Active, GrantId = grantId
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = debitAccountId, CompanyId = companyId, Code = "6200", Name = "Project labour cost", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = creditAccountId, CompanyId = companyId, Code = "2200", Name = "Accrued project labour", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Timesheets.Add(new Timesheet
            {
                Id = timesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                Date = new DateTime(2026, 12, 10), Hours = 10m, IsApproved = true,
                ApprovedBy = approvedBy
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "PRJ-WH",
                Name = "Project materials warehouse", IsActive = true
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = materialItemId, CompanyId = companyId, Sku = "PRJ-MATERIAL",
                Name = "Project material", UnitOfMeasure = "EA", AssetAccountId = debitAccountId,
                CogsAccountId = debitAccountId, QuantityOnHand = 4m, AverageCost = 15m,
                ValuationMethod = ValuationMethod.AVCO, IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    Id = materialMovementId, CompanyId = companyId, InventoryItemId = materialItemId,
                    WarehouseId = warehouseId, ProjectId = projectId, MovementDate = new DateTime(2026, 12, 10),
                    MovementType = MovementType.ProductionIssue, Quantity = -4m, UnitCost = 15m,
                    Reference = "PRJ-MATERIAL-ISSUE"
                },
                new InventoryMovement
                {
                    Id = supplierReturnMovementId, CompanyId = companyId, InventoryItemId = materialItemId,
                    WarehouseId = warehouseId, ProjectId = projectId, MovementDate = new DateTime(2026, 12, 12),
                    MovementType = MovementType.SupplierReturn, Quantity = -2m, UnitCost = 30m,
                    Reference = "SR-PRJ-001-MATERIAL"
                });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "PRJ-VENDOR",
                Name = "Project supplier", Currency = "USD", IsApproved = true, IsBlacklisted = false
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "PRJ-AP-SUPPLIER",
                Name = "Project AP supplier", Currency = "USD", IsActive = true
            });
            seed.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = purchaseOrderId, CompanyId = companyId, PoNo = "PO-PRJ-001",
                VendorId = vendorId, ProjectId = projectId, GrantId = grantId,
                IssueDate = new DateTime(2026, 12, 1),
                Status = PurchaseOrderStatus.Partial, Currency = "USD", Total = 240m,
                Lines = new List<PurchaseOrderLine>
                {
                    new PurchaseOrderLine
                    {
                        Id = purchaseOrderLineId, InventoryItemId = materialItemId,
                        QuantityOrdered = 8m, QuantityReceived = 8m, UnitCost = 30m, LineTotal = 240m
                    }
                }
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = goodsReceiptJournalId, CompanyId = companyId, EntryNo = "TEST-GRN-PRJ-001",
                EntryDate = new DateTime(2026, 12, 10), PeriodId = seed.AccountingPeriods.Local.Single().Id,
                Source = JournalSource.Inventory, Reference = "GRN-PRJ-001", Status = JournalStatus.Posted
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = goodsReceiptMovementId, CompanyId = companyId, InventoryItemId = materialItemId,
                WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 10),
                MovementType = MovementType.GRN, Quantity = 8m, UnitCost = 30m,
                Reference = "GRN-PRJ-001", JournalEntryId = goodsReceiptJournalId
            });
            seed.GoodsReceipts.Add(new GoodsReceipt
            {
                Id = goodsReceiptId, CompanyId = companyId, GrnNo = "GRN-PRJ-001",
                PurchaseOrderId = purchaseOrderId, ReceiptDate = new DateTime(2026, 12, 10),
                WarehouseId = warehouseId,
                Lines = new List<GoodsReceiptLine>
                {
                    new GoodsReceiptLine
                    {
                        Id = goodsReceiptLineId, PurchaseOrderLineId = purchaseOrderLineId,
                        InventoryItemId = materialItemId, QuantityReceived = 8m, UnitCost = 30m,
                        InventoryMovementId = goodsReceiptMovementId
                    }
                }
            });
            seed.SupplierReturns.Add(new SupplierReturn
            {
                Id = supplierReturnId, CompanyId = companyId, ReturnNumber = "SR-PRJ-001",
                GoodsReceiptId = goodsReceiptId, PurchaseOrderId = purchaseOrderId,
                ReturnDate = new DateTime(2026, 12, 12), Reason = "Damaged materials",
                Status = "Posted", PreparedBy = preparedBy, PostedBy = journalPoster,
                PostedAt = new DateTime(2026, 12, 12),
                Lines = new List<SupplierReturnLine>
                {
                    new SupplierReturnLine
                    {
                        Id = supplierReturnLineId, CompanyId = companyId,
                        GoodsReceiptLineId = goodsReceiptLineId, InventoryItemId = materialItemId,
                        Quantity = 2m, UnitCost = 30m, InventoryMovementId = supplierReturnMovementId
                    }
                }
            });
            await seed.SaveChangesAsync();
        }

        Guid planId;
        Guid costJournalId;
        Guid closeoutId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var service = new ProjectService(ctx, gl);
            var plan = await service.CreateResourcePlanAsync(companyId, projectId, "Employee",
                "Project engineer hours", employeeId, null, null, null, "Hours", 10m, 20m,
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), preparedBy);
            planId = plan.Id;
            Assert.Equal("Draft", plan.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateResourcePlanAsync(companyId, projectId, "Employee",
                    "Duplicate overlapping engineer allocation", employeeId, null, null, null, "Hours", 2m, 20m,
                    new DateTime(2026, 12, 15), new DateTime(2026, 12, 20), preparedBy));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveResourcePlanAsync(companyId, planId, preparedBy));
            await service.ApproveResourcePlanAsync(companyId, planId, approvedBy);

            var cost = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "Timesheet", timesheetId, new DateTime(2026, 12, 10), 200m,
                debitAccountId, creditAccountId, preparedBy);
            costJournalId = cost.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostProjectCostJournalAsync(companyId, costJournalId, preparedBy));
            var postedCost = await service.PostProjectCostJournalAsync(companyId, costJournalId, journalPoster);
            Assert.Equal("Posted", postedCost.Status);
            Assert.NotNull(postedCost.JournalEntryId);
            var postedCostLines = await ctx.JournalLines.Where(x =>
                x.JournalEntryId == postedCost.JournalEntryId).ToListAsync();
            Assert.Equal(2, postedCostLines.Count);
            Assert.All(postedCostLines, line =>
            {
                Assert.Equal(grantId, line.GrantId);
                Assert.Equal(projectId, line.ProjectId);
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareProjectCostJournalAsync(companyId, projectId,
                    "Timesheet", timesheetId, new DateTime(2026, 12, 10), 200m,
                    debitAccountId, creditAccountId, preparedBy));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteResourcePlanAsync(companyId, planId, 9m, 180m, completedBy));
            var completedPlan = await service.CompleteResourcePlanAsync(companyId, planId, 10m, 200m, completedBy);
            Assert.Equal("Completed", completedPlan.Status);
            Assert.Equal(200m, completedPlan.ActualCost);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateResourcePlanAsync(companyId, projectId, "InventoryItem",
                    "Mismatched material unit", null, materialItemId, null, warehouseId, "KG", 4m, 15m,
                    new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), preparedBy));
            var materialPlan = await service.CreateResourcePlanAsync(companyId, projectId, "InventoryItem",
                "Project material issue", null, materialItemId, null, warehouseId, "EA", 4m, 15m,
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), preparedBy);
            await service.ApproveResourcePlanAsync(companyId, materialPlan.Id, approvedBy);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteResourcePlanAsync(companyId, materialPlan.Id, 3m, 45m, completedBy));
            var completedMaterialPlan = await service.CompleteResourcePlanAsync(
                companyId, materialPlan.Id, 4m, 60m, completedBy);
            Assert.Equal("Completed", completedMaterialPlan.Status);
            Assert.Equal(60m, completedMaterialPlan.ActualCost);
            var materialCost = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "InventoryMovement", materialMovementId, new DateTime(2026, 12, 10), 60m,
                debitAccountId, creditAccountId, preparedBy);
            await service.PostProjectCostJournalAsync(companyId, materialCost.Id, journalPoster);

            var vendorPlan = await service.CreateResourcePlanAsync(companyId, projectId, "Vendor",
                "Project supplier deliveries", null, null, vendorId, warehouseId, "EA", 8m, 30m,
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), preparedBy);
            await service.ApproveResourcePlanAsync(companyId, vendorPlan.Id, approvedBy);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteResourcePlanAsync(companyId, vendorPlan.Id, 7m, 210m, completedBy));
            var sourceReceiptLine = await ctx.GoodsReceiptLines.SingleAsync(x => x.Id == goodsReceiptLineId);
            var sourceMovementId = sourceReceiptLine.InventoryMovementId;
            sourceReceiptLine.InventoryMovementId = null;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteResourcePlanAsync(companyId, vendorPlan.Id, 6m, 180m, completedBy));
            sourceReceiptLine.InventoryMovementId = sourceMovementId;
            await ctx.SaveChangesAsync();
            var completedVendorPlan = await service.CompleteResourcePlanAsync(
                companyId, vendorPlan.Id, 6m, 180m, completedBy);
            Assert.Equal("Completed", completedVendorPlan.Status);
            Assert.Equal(180m, completedVendorPlan.ActualCost);
            var vendorCost = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "ResourcePlan", vendorPlan.Id, new DateTime(2026, 12, 12), 180m,
                debitAccountId, creditAccountId, preparedBy);
            await service.PostProjectCostJournalAsync(companyId, vendorCost.Id, journalPoster);

            var costJournalIds = await ctx.ProjectCostJournals.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId && x.Status == "Posted")
                .Select(x => x.JournalEntryId!.Value).ToListAsync();
            var allProjectCostLines = await ctx.JournalLines.Where(x =>
                costJournalIds.Contains(x.JournalEntryId)).ToListAsync();
            Assert.Equal(6, allProjectCostLines.Count);
            Assert.All(allProjectCostLines, line =>
            {
                Assert.Equal(grantId, line.GrantId);
                Assert.Equal(projectId, line.ProjectId);
            });
            var donorReport = await new GrantService(ctx, gl, new TaxComplianceService(ctx))
                .GenerateDonorReportAsync(companyId, grantId,
                    new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
            Assert.Equal(440m, donorReport.TotalActual);

            // A later AP invoice for the same vendor/project delivery must not create a second
            // cost journal after the completed vendor plan has already been costed.
            ctx.ApInvoices.Add(new ApInvoice
            {
                Id = vendorInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "AP-PRJ-001", InvoiceDate = new DateTime(2026, 12, 12),
                DueDate = new DateTime(2027, 1, 11), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 180m, Total = 180m, Outstanding = 180m,
                Status = InvoiceStatus.Posted, PurchaseOrderId = purchaseOrderId,
                ProjectId = projectId, GrantId = grantId, MatchStatus = "Matched"
            });
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareProjectCostJournalAsync(companyId, projectId, "ApInvoice",
                    vendorInvoiceId, new DateTime(2026, 12, 12), 180m,
                    debitAccountId, creditAccountId, preparedBy));
            ctx.ApInvoices.Remove(await ctx.ApInvoices.SingleAsync(x => x.Id == vendorInvoiceId));
            await ctx.SaveChangesAsync();

            var orphanedPostedCost = new ProjectCostJournal
            {
                CompanyId = companyId, ProjectId = projectId, SourceType = "Timesheet",
                SourceId = Guid.NewGuid(), CostDate = new DateTime(2026, 12, 10),
                Amount = 1m, DebitAccountId = debitAccountId, CreditAccountId = creditAccountId,
                Status = "Posted", PreparedBy = preparedBy, PostedBy = journalPoster,
                PostedAt = DateTime.UtcNow, JournalEntryId = Guid.NewGuid()
            };
            ctx.ProjectCostJournals.Add(orphanedPostedCost);
            await ctx.SaveChangesAsync();
            var blockedCloseout = await service.PrepareProjectCloseoutAsync(companyId, projectId, closeoutPreparer);
            Assert.Equal("Blocked", blockedCloseout.Status);
            Assert.Equal(1, blockedCloseout.UnreconciledCostCount);
            Assert.Equal(440m, blockedCloseout.TotalActualCost);
            ctx.ProjectCloseouts.Remove(blockedCloseout);
            ctx.ProjectCostJournals.Remove(orphanedPostedCost);
            await ctx.SaveChangesAsync();

            // All source types must fail closed when their journal link is missing,
            // not just timesheets. A posted status alone is not accounting evidence.
            foreach (var sourceType in new[] { "InventoryMovement", "ApInvoice", "ResourcePlan" })
            {
                var orphan = new ProjectCostJournal
                {
                    CompanyId = companyId, ProjectId = projectId, SourceType = sourceType,
                    SourceId = Guid.NewGuid(), CostDate = new DateTime(2026, 12, 10),
                    Amount = 1m, DebitAccountId = debitAccountId, CreditAccountId = creditAccountId,
                    Status = "Posted", PreparedBy = preparedBy, PostedBy = journalPoster,
                    PostedAt = DateTime.UtcNow, JournalEntryId = Guid.NewGuid()
                };
                ctx.ProjectCostJournals.Add(orphan);
                await ctx.SaveChangesAsync();
                var blocked = await service.PrepareProjectCloseoutAsync(companyId, projectId, closeoutPreparer);
                Assert.Equal("Blocked", blocked.Status);
                Assert.Equal(1, blocked.UnreconciledCostCount);
                Assert.Equal(440m, blocked.TotalActualCost);
                ctx.ProjectCloseouts.Remove(blocked);
                ctx.ProjectCostJournals.Remove(orphan);
                await ctx.SaveChangesAsync();
            }

            var closeout = await service.PrepareProjectCloseoutAsync(companyId, projectId, closeoutPreparer);
            closeoutId = closeout.Id;
            Assert.Equal("Draft", closeout.Status);
            Assert.Equal(0, closeout.OpenTaskCount);
            Assert.Equal(0, closeout.UnapprovedTimesheetCount);
            Assert.Equal(0, closeout.OpenResourcePlanCount);
            Assert.Equal(0, closeout.UnbilledMilestoneCount);
            Assert.Equal(0, closeout.UnreconciledCostCount);
            Assert.Equal(440m, closeout.TotalActualCost);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveProjectCloseoutAsync(companyId, closeoutId, closeoutPreparer));
            var approvedCloseout = await service.ApproveProjectCloseoutAsync(companyId, closeoutId, closeoutApprover);
            Assert.Equal("Approved", approvedCloseout.Status);

            // A completed plan's approved commercial basis remains part of closeout evidence.
            // Changing its planned rate after approval must invalidate that approval even
            // when the posted actual-cost journal itself has not changed.
            var planForCloseout = await ctx.ProjectResourcePlans.SingleAsync(x => x.Id == planId);
            planForCloseout.PlannedUnitCost = 25m;
            await ctx.SaveChangesAsync();
            var staleCloseout = await service.CloseProjectAsync(companyId, closeoutId, closer);
            Assert.Equal("Blocked", staleCloseout.Status);
            Assert.Null(staleCloseout.ApprovedBy);
            Assert.Contains("\"PlannedUnitCost\":25", staleCloseout.EvidenceJson);
            Assert.True(staleCloseout.UnreconciledCostCount > 0);

            // Restore the approved plan rate; closeout must still require a fresh review.
            completedPlan.PlannedUnitCost = 20m;
            await ctx.SaveChangesAsync();
            Assert.Equal("Approved", (await service.ApproveProjectCloseoutAsync(
                companyId, closeoutId, closeoutApprover)).Status);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseProjectAsync(companyId, closeoutId, closeoutApprover));
            var closed = await service.CloseProjectAsync(companyId, closeoutId, closer);
            Assert.Equal("Closed", closed.Status);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(ProjectStatus.Completed, (await verify.Projects.SingleAsync(x => x.Id == projectId)).Status);
        var savedPlan = await verify.ProjectResourcePlans.SingleAsync(x => x.Id == planId);
        Assert.Equal(10m, savedPlan.ActualQuantity);
        Assert.Equal(200m, savedPlan.ActualCost);
        var savedJournal = await verify.ProjectCostJournals.SingleAsync(x => x.Id == costJournalId);
        Assert.Equal("Posted", savedJournal.Status);
        Assert.NotNull(savedJournal.JournalEntryId);
        var savedCloseout = await verify.ProjectCloseouts.SingleAsync(x => x.Id == closeoutId);
        Assert.Equal("Closed", savedCloseout.Status);
        Assert.Contains("\"BlockerCount\":0", savedCloseout.EvidenceJson);
    }
    [PostgresFact]
    public async Task Project_closeout_excludes_a_cost_journal_with_a_posted_reversal_without_deleting_ledger_history()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var originalJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var costJournalId = Guid.NewGuid();
        var debitAccountId = Guid.NewGuid();
        var creditAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Project reversal evidence tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Project reversal evidence company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-REVERSAL-EVIDENCE",
                Name = "Reversal evidence project", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 12, 31), Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = debitAccountId, CompanyId = companyId, Code = "6200", Name = "Project cost", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = creditAccountId, CompanyId = companyId, Code = "2200", Name = "Accrued project cost", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = originalJournalId, CompanyId = companyId, EntryNo = "TEST-PRJ-ORIGINAL",
                    EntryDate = new DateTime(2026, 12, 10), PeriodId = periodId,
                    Source = JournalSource.Manual, Reference = "TEST-PRJ-ORIGINAL",
                    Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = reversalJournalId, CompanyId = companyId, EntryNo = "TEST-PRJ-REVERSAL",
                    EntryDate = new DateTime(2026, 12, 15), PeriodId = periodId,
                    Source = JournalSource.Manual, Reference = "TEST-PRJ-REVERSAL",
                    Status = JournalStatus.Posted, ReversalOfId = originalJournalId
                });
            seed.ProjectCostJournals.Add(new ProjectCostJournal
            {
                Id = costJournalId, CompanyId = companyId, ProjectId = projectId,
                SourceType = "Manual", SourceId = Guid.NewGuid(), CostDate = new DateTime(2026, 12, 10),
                Amount = 200m, DebitAccountId = debitAccountId, CreditAccountId = creditAccountId,
                Status = "Posted", PreparedBy = Guid.NewGuid(), PostedBy = Guid.NewGuid(),
                PostedAt = new DateTime(2026, 12, 10), JournalEntryId = originalJournalId
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var closeout = await service.PrepareProjectCloseoutAsync(companyId, projectId, Guid.NewGuid());

        Assert.Equal("Blocked", closeout.Status);
        Assert.Equal(1, closeout.UnreconciledCostCount);
        Assert.Equal(0m, closeout.TotalActualCost);
        Assert.Contains(costJournalId.ToString(), closeout.EvidenceJson);
        Assert.Equal(2, await ctx.JournalEntries.CountAsync(x => x.CompanyId == companyId));
        Assert.Equal(JournalStatus.Posted,
            (await ctx.JournalEntries.SingleAsync(x => x.Id == originalJournalId)).Status);
        Assert.Equal(originalJournalId,
            (await ctx.ProjectCostJournals.SingleAsync(x => x.Id == costJournalId)).JournalEntryId);
    }


    [PostgresFact]
    public async Task Project_cost_journal_can_be_reversed_and_replaced_only_with_linked_reversal_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var movementId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var debitId = Guid.NewGuid();
        var creditId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var poster = Guid.NewGuid();
        var reverser = Guid.NewGuid();
        var replacementPoster = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Project cost reversal acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = debitId, CompanyId = companyId, Code = "6200", Name = "Project costs", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = creditId, CompanyId = companyId, Code = "1300", Name = "Inventory clearing", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "cost-reversal-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Cost", LastName = "Manager"
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-COST-REV",
                Name = "Project cost reversal", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2027, 12, 31),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "PRJ-COST-ITEM",
                Name = "Project cost material", AssetAccountId = creditId, CogsAccountId = debitId,
                QuantityOnHand = 0m, AverageCost = 10m, IsActive = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = movementId, CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 10), MovementType = MovementType.ProductionIssue,
                Quantity = -2m, UnitCost = 10m, Reference = "PROJECT-COST-SOURCE", ProjectId = projectId
            });
            await seed.SaveChangesAsync();
        }

        Guid originalCostId;
        Guid reversalJournalId;
        Guid replacementCostId;
        await using (var ctx = db.NewContext(companyId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var service = new ProjectService(ctx, gl);
            var original = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "InventoryMovement", movementId, new DateTime(2026, 12, 10), 20m,
                debitId, creditId, preparer);
            originalCostId = original.Id;
            var posted = await service.PostProjectCostJournalAsync(companyId, original.Id, poster);
            Assert.Equal("Posted", posted.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareProjectCostJournalAsync(companyId, projectId, "InventoryMovement",
                    movementId, new DateTime(2026, 12, 10), 20m, debitId, creditId, preparer));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReverseProjectCostJournalAsync(companyId, original.Id,
                    new DateTime(2026, 12, 20), "Correct source allocation", poster));
            var reversed = await service.ReverseProjectCostJournalAsync(companyId, original.Id,
                new DateTime(2026, 12, 20), "Correct source allocation", reverser);
            Assert.Equal("Reversed", reversed.Status);
            Assert.NotNull(reversed.ReversalJournalEntryId);
            reversalJournalId = reversed.ReversalJournalEntryId!.Value;

            var replacement = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "InventoryMovement", movementId, new DateTime(2026, 12, 10), 20m,
                debitId, creditId, preparer);
            replacementCostId = replacement.Id;
            Assert.NotEqual(originalCostId, replacementCostId);
            await service.PostProjectCostJournalAsync(companyId, replacement.Id, replacementPoster);

            var closeout = await service.PrepareProjectCloseoutAsync(companyId, projectId, Guid.NewGuid());
            Assert.Equal("Draft", closeout.Status);
            Assert.Equal(0, closeout.UnreconciledCostCount);
            Assert.Equal(20m, closeout.TotalActualCost);
        }

        await using var verify = db.NewContext(companyId);
        var savedOriginal = await verify.ProjectCostJournals.SingleAsync(x => x.Id == originalCostId);
        Assert.Equal("Reversed", savedOriginal.Status);
        Assert.Equal(reversalJournalId, savedOriginal.ReversalJournalEntryId);
        var reversal = await verify.JournalEntries.SingleAsync(x => x.Id == reversalJournalId);
        Assert.Equal(JournalStatus.Posted, reversal.Status);
        Assert.Equal((await verify.ProjectCostJournals.SingleAsync(x => x.Id == originalCostId)).JournalEntryId,
            reversal.ReversalOfId);
        Assert.Equal("Posted", (await verify.ProjectCostJournals.SingleAsync(x => x.Id == replacementCostId)).Status);
        Assert.Equal(2, await verify.ProjectCostJournals.CountAsync(x =>
            x.CompanyId == companyId && x.SourceType == "InventoryMovement" && x.SourceId == movementId));
    }

    [PostgresFact]
    public async Task Project_milestone_partial_billings_reconcile_to_AR_invoices_and_closeout_total()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var arId = Guid.NewGuid();
        var vatControlId = Guid.NewGuid();
        var vatOutputId = Guid.NewGuid();
        var taxCodeId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var biller = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Milestone billing tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Milestone billing company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "milestone-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Milestone", LastName = "Manager"
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "C-MILESTONE",
                Name = "Milestone customer", Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4100", Name = "Project revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = arId, CompanyId = companyId, Code = "1200", Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatControlId, CompanyId = companyId, Code = "2150", Name = "VAT control", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatOutputId, CompanyId = companyId, Code = "2160", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.TaxCodes.Add(new TaxCode
            {
                Id = taxCodeId, CompanyId = companyId, Code = "VAT7", Name = "VAT 7%",
                Rate = 0.07m, Type = TaxType.VAT, IsActive = true,
                EffectiveFrom = new DateTime(2026, 1, 1)
            });
            seed.TaxAccountMappings.Add(new TaxAccountMapping
            {
                CompanyId = companyId, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT",
                TaxCodeId = taxCodeId, GlAccountId = vatOutputId, VersionNumber = 1,
                EffectiveFrom = new DateTime(2026, 1, 1), Status = TaxConfigurationStatus.Approved,
                ApprovedBy = approver, ApprovedAt = new DateTime(2026, 1, 1)
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-MILESTONE",
                Name = "Partial milestone billing", ManagerId = managerId, ClientId = customerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2027, 12, 31),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        Guid milestoneId;
        Guid creditNoteId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var ar = new ArService(ctx, gl);
            var service = new ProjectService(ctx, gl, ar);
            var milestone = await service.CreateMilestoneAsync(companyId, projectId,
                "Design and mobilisation", null, new DateTime(2026, 12, 15), 100m, "USD", 1m,
                revenueId, arId, vatControlId, vatOutputId, taxCodeId, preparer);
            milestoneId = milestone.Id;
            await service.ApproveMilestoneAsync(companyId, milestoneId, approver);

            var first = await service.BillMilestoneAsync(companyId, milestoneId, biller,
                amountToBill: 10.5m);
            Assert.Equal("PartiallyBilled", first.Status);
            Assert.Equal(10.5m, first.BilledAmount);
            Assert.NotNull(first.InvoiceId);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.BillMilestoneAsync(companyId, milestoneId, biller, amountToBill: 90.1m));
            Assert.Equal(1, await ctx.ProjectMilestoneBillings.CountAsync(x =>
                x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId));

            var firstInvoiceId = first.InvoiceId!.Value;
            creditNoteId = Guid.NewGuid();
            var creditJournal = await gl.PostAsync(companyId, new DateTime(2026, 12, 22),
                JournalSource.AR, "Project milestone credit note", "CN-MILESTONE-001",
                new[]
                {
                    new GlLineRequest(revenueId, 10m, 0m, "USD", 1m, null, "Milestone revenue reversal"),
                    new GlLineRequest(vatOutputId, 0.7m, 0m, "USD", 1m, null, "VAT output reversal"),
                    new GlLineRequest(arId, 0m, 10.7m, "USD", 1m, null, "Receivable credit")
                }, CancellationToken.None, Guid.NewGuid());
            var invoice = await ctx.ArInvoices.SingleAsync(x => x.Id == firstInvoiceId);
            Assert.Equal(0.74m, invoice.VatAmount);
            Assert.Equal(11.24m, invoice.Total);
            invoice.Outstanding = invoice.Total - 10.7m;
            ctx.ArCreditNotes.Add(new ArCreditNote
            {
                Id = creditNoteId, CompanyId = companyId, CreditNoteNo = "CN-MILESTONE-001",
                ArInvoiceId = firstInvoiceId, CustomerId = customerId, Amount = 10.7m,
                Reason = "Approved milestone scope reduction", Status = "Posted",
                JournalEntryId = creditJournal.Id, RevenueReversalAccountId = revenueId,
                ArControlAccountId = arId, VatOutputAccountId = vatOutputId,
                PreparedBy = preparer, ApprovedBy = approver
            });
            await ctx.SaveChangesAsync();
            var linkedCredit = await service.LinkMilestoneCreditNoteAsync(
                companyId, milestoneId, creditNoteId, Guid.NewGuid());
            Assert.Equal(10m, linkedCredit.Amount);
            var afterCredit = await ctx.ProjectMilestones.SingleAsync(x => x.Id == milestoneId);
            Assert.Equal("PartiallyBilled", afterCredit.Status);
            Assert.Equal(10.5m, afterCredit.BilledAmount);
            Assert.Equal(10m, afterCredit.CreditedAmount);

            // A balanced journal is not sufficient: its exact AR control and gross
            // credit must reconcile to the credit-note header before it affects milestone revenue.
            var mismatchedCreditJournal = await gl.PostAsync(companyId, new DateTime(2026, 12, 23),
                JournalSource.AR, "Mismatched project milestone credit", "CN-MILESTONE-MISMATCH-001",
                new[]
                {
                    new GlLineRequest(revenueId, 0.5m, 0m, "USD", 1m, null, "Revenue reversal"),
                    new GlLineRequest(vatOutputId, 0.1m, 0m, "USD", 1m, null, "VAT reversal"),
                    new GlLineRequest(arId, 0m, 0.6m, "USD", 1m, null, "Receivable credit")
                }, CancellationToken.None, Guid.NewGuid());
            var mismatchedCreditId = Guid.NewGuid();
            ctx.ArCreditNotes.Add(new ArCreditNote
            {
                Id = mismatchedCreditId, CompanyId = companyId,
                CreditNoteNo = "CN-MILESTONE-MISMATCH-001", ArInvoiceId = firstInvoiceId,
                CustomerId = customerId, Amount = 0.5m,
                Reason = "Journal gross amount exceeds credit-note header",
                Status = "Posted", JournalEntryId = mismatchedCreditJournal.Id,
                RevenueReversalAccountId = revenueId, ArControlAccountId = arId,
                VatOutputAccountId = vatOutputId, PreparedBy = preparer, ApprovedBy = approver
            });
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.LinkMilestoneCreditNoteAsync(companyId, milestoneId,
                    mismatchedCreditId, Guid.NewGuid()));

            async Task<(bool Success, string? Error)> TryConcurrentBillingAsync()
            {
                await using var independent = db.NewContext(companyId, tenantId: tenantId);
                var independentGl = new GlPostingService(independent,
                    new AuditService(independent), new JournalControlOptions());
                var independentService = new ProjectService(independent, independentGl,
                    new ArService(independent, independentGl));
                try
                {
                    await independentService.BillMilestoneAsync(companyId, milestoneId, biller,
                        amountToBill: 99.5m);
                    return (true, null);
                }
                catch (InvalidOperationException ex) { return (false, ex.Message); }
            }
            var concurrentBilling = await Task.WhenAll(
                TryConcurrentBillingAsync(), TryConcurrentBillingAsync());
            Assert.Single(concurrentBilling.Where(x => x.Success));
            Assert.Single(concurrentBilling.Where(x => !x.Success));
            await ctx.Entry(afterCredit).ReloadAsync();
            var second = afterCredit;
            Assert.Equal("Billed", second.Status);
            Assert.Equal(110m, second.BilledAmount);
            Assert.Equal(10m, second.CreditedAmount);
            Assert.NotNull(second.InvoiceId);
            Assert.Equal(2, await ctx.ProjectMilestoneBillings.CountAsync(x =>
                x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId));
            Assert.Equal(1, await ctx.ProjectMilestoneCredits.CountAsync(x =>
                x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId));

            var closeout = await service.PrepareProjectCloseoutAsync(companyId, projectId, Guid.NewGuid());
            Assert.Equal("Draft", closeout.Status);
            Assert.Equal(0, closeout.UnbilledMilestoneCount);
            Assert.Equal(100m, closeout.TotalBilled);
            Assert.Contains("\"InvalidMilestoneBillings\":[]", closeout.EvidenceJson);
            Assert.Contains("\"InconsistentMilestones\":[]", closeout.EvidenceJson);

            // Closeout must recheck the linked credit journal, not merely trust the
            // persisted milestone-credit amount and a posted journal reference.
            var firstBillingId = await ctx.ProjectMilestoneBillings
                .Where(x => x.CompanyId == companyId && x.InvoiceId == firstInvoiceId)
                .Select(x => x.Id).SingleAsync();
            ctx.ProjectMilestoneCredits.Add(new ProjectMilestoneCredit
            {
                CompanyId = companyId, ProjectMilestoneId = milestoneId,
                ProjectMilestoneBillingId = firstBillingId, CreditNoteId = mismatchedCreditId,
                InvoiceId = firstInvoiceId, Amount = 0.4m,
                LinkedBy = Guid.NewGuid(), LinkedAt = DateTime.UtcNow
            });
            afterCredit.CreditedAmount = 10.4m;
            await ctx.SaveChangesAsync();
            var blockedCloseout = await service.ApproveProjectCloseoutAsync(
                companyId, closeout.Id, Guid.NewGuid());
            Assert.Equal("Blocked", blockedCloseout.Status);
            Assert.Contains(mismatchedCreditId.ToString(), blockedCloseout.EvidenceJson);
            Assert.Contains("\"InvalidMilestoneCredits\":[", blockedCloseout.EvidenceJson);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var billingRecords = await verify.ProjectMilestoneBillings.Where(x =>
            x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId)
            .OrderBy(x => x.Amount).ToListAsync();
        Assert.Equal(new[] { 10.5m, 99.5m }, billingRecords.Select(x => x.Amount).ToArray());
        Assert.Equal(10.4m, await verify.ProjectMilestoneCredits.Where(x =>
            x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId).SumAsync(x => x.Amount));
        var savedMilestone = await verify.ProjectMilestones.SingleAsync(x => x.Id == milestoneId);
        Assert.Equal(110m, savedMilestone.BilledAmount);
        Assert.Equal(10.4m, savedMilestone.CreditedAmount);
        var invoices = await verify.ArInvoices.Where(x =>
            billingRecords.Select(b => b.InvoiceId).Contains(x.Id)).ToListAsync();
        Assert.Equal(new[] { 11.24m, 106.47m }, invoices.Select(x => x.Total).OrderBy(x => x).ToArray());
        Assert.All(invoices, x => Assert.Equal(InvoiceStatus.Posted, x.Status));
        var immutableCredit = await verify.ProjectMilestoneCredits.SingleAsync(x =>
            x.CompanyId == companyId && x.CreditNoteId == creditNoteId);
        immutableCredit.Amount = 9m;
        await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task Project_closeout_serializes_against_concurrent_task_creation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var preparedBy = Guid.NewGuid();
        var approvedBy = Guid.NewGuid();
        var closedBy = Guid.NewGuid();
        var closeoutId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Project closeout concurrency",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-CLOSEOUT-RACE",
                Name = "Closeout concurrency project", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2027, 12, 31), Budget = 1000m, Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using (var prepare = db.NewContext(companyId))
        {
            var service = new ProjectService(prepare);
            var preparedCloseout = await service.PrepareProjectCloseoutAsync(companyId, projectId, preparedBy);
            closeoutId = preparedCloseout.Id;
            Assert.Equal("Draft", preparedCloseout.Status);
            var approved = await service.ApproveProjectCloseoutAsync(companyId, closeoutId, approvedBy);
            Assert.Equal("Approved", approved.Status);
        }

        async Task<(bool Success, string? Error)> TryClose()
        {
            await using var ctx = db.NewContext(companyId);
            try
            {
                var result = await new ProjectService(ctx).CloseProjectAsync(companyId, closeoutId, closedBy);
                return (result.Status == "Closed", null);
            }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
        }

        async Task<(bool Success, string? Error)> TryCreateTask()
        {
            await using var ctx = db.NewContext(companyId);
            try
            {
                await new ProjectService(ctx).CreateTaskAsync(companyId, projectId,
                    "Concurrent delivery task", null, null, 4m, null);
                return (true, null);
            }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
        }

        var results = await Task.WhenAll(TryClose(), TryCreateTask());
        Assert.Single(results.Where(x => x.Success));

        await using var verify = db.NewContext(companyId);
        var project = await verify.Projects.SingleAsync(x => x.Id == projectId);
        var tasks = await verify.ProjectTasks.Where(x => x.ProjectId == projectId).ToListAsync();
        var closeout = await verify.ProjectCloseouts.SingleAsync(x => x.Id == closeoutId);
        if (project.Status == ProjectStatus.Completed)
        {
            Assert.Empty(tasks);
            Assert.Equal("Closed", closeout.Status);
        }
        else
        {
            Assert.Equal(ProjectStatus.Active, project.Status);
            Assert.Single(tasks);
            Assert.Equal("Blocked", closeout.Status);
            Assert.Null(closeout.ApprovedBy);
        }
    }

    [PostgresFact]
    public async Task Project_closeout_requires_fresh_approval_when_nonblocking_evidence_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var closer = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Closeout evidence",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Projects.Add(new Project { Id = projectId, CompanyId = companyId,
                ProjectNo = "PRJ-EVIDENCE", Name = "Evidence", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2027, 12, 31), Budget = 1000m, Status = ProjectStatus.Active });
            await seed.SaveChangesAsync();
        }
        Guid closeoutId;
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new ProjectService(ctx);
            closeoutId = (await service.PrepareProjectCloseoutAsync(companyId, projectId, preparer)).Id;
            Assert.Equal("Approved", (await service.ApproveProjectCloseoutAsync(companyId, closeoutId, approver)).Status);
        }
        await using (var ctx = db.NewContext(companyId))
        {
            var project = await ctx.Projects.SingleAsync(x => x.Id == projectId);
            project.Budget = 1200m;
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new ProjectService(ctx);
            var stale = await service.CloseProjectAsync(companyId, closeoutId, closer);
            Assert.Equal("Draft", stale.Status);
            Assert.Null(stale.ApprovedBy);
            Assert.Equal("Approved", (await service.ApproveProjectCloseoutAsync(companyId, closeoutId, approver)).Status);
            Assert.Equal("Closed", (await service.CloseProjectAsync(companyId, closeoutId, closer)).Status);
        }
    }
    [PostgresFact]
    public async Task Sales_order_capture_reads_customer_only_after_company_configuration_lock_is_acquired()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Sales-order configuration-lock company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "SO-LOCK-CUSTOMER",
                Name = "Sales-order lock customer", Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "SO-LOCK-ITEM",
                Name = "Sales-order lock item", UnitOfMeasure = "EA",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId, IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var blocker = db.NewContext(companyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<SalesOrder> Capture()
        {
            await using var context = db.NewContext(companyId);
            var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
            var service = new CrmService(context, new ArService(context, gl));
            return await service.CreateSalesOrderAsync(companyId, customerId,
                new DateTime(2026, 12, 20),
                new[] { new SalesOrderLineRequest(itemId, 1m, 25m) });
        }

        var capture = Capture();
        await Task.Delay(150);
        Assert.False(capture.IsCompleted,
            "Sales-order capture must wait for the shared company-accounting-configuration lock before reading its customer.");

        await using (var deactivate = db.NewContext(companyId))
        {
            var customer = await deactivate.Customers.SingleAsync(x => x.Id == customerId);
            customer.IsActive = false;
            await deactivate.SaveChangesAsync();
        }

        await held.CommitAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
        Assert.Contains("customer must be active", error.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(companyId);
        Assert.Empty(await verify.SalesOrders.Where(x => x.CompanyId == companyId).ToListAsync());
    }

    [PostgresFact]
    public async Task Project_budget_capture_reads_manager_only_after_company_configuration_lock_is_acquired()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Project budget configuration-lock company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "project-lock-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project",
                LastName = "Manager", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var blocker = db.NewContext(companyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<IActionResult> Create()
        {
            await using var context = db.NewContext(companyId, actorId);
            var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
            var controller = new ProjectsController(context, new ProjectService(context, gl,
                new ArService(context, gl)), new AuditService(context));
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", actorId.ToString())
                    }, "integration-test"))
                }
            };
            return await controller.CreateProject(new Project
            {
                ProjectNo = "PRJ-CONFIG-LOCK-001",
                Name = "Project budget lock test",
                ManagerId = managerId,
                StartDate = new DateTime(2026, 12, 20),
                Budget = 1000m
            }, CancellationToken.None);
        }

        var create = Create();
        await Task.Delay(150);
        Assert.False(create.IsCompleted,
            "Project budget capture must wait for the shared company-accounting-configuration lock before reading its manager.");

        await using (var deactivate = db.NewContext(companyId))
        {
            var manager = await deactivate.Users.SingleAsync(x => x.Id == managerId);
            manager.IsActive = false;
            await deactivate.SaveChangesAsync();
        }

        await held.CommitAsync();
        var result = await create;
        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("manager must be an active user", badRequest.Value!.ToString(),
            StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(companyId);
        Assert.Empty(await verify.Projects.Where(x => x.CompanyId == companyId).ToListAsync());
    }

}
