using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProcurementChangeOrderIntegrationTests
{
    private static ProcurementLifecycleService Lifecycle(ApexErpDbContext context, DateTime now)
    {
        var audit = new AuditService(context);
        return new ProcurementLifecycleService(context, new ZimbabweProcurementCalendarService(context),
            audit, () => now, new PublicSectorService(context, audit));
    }

    private static InventoryMovement AddPostedGrnEvidence(
        ApexErpDbContext context, Guid companyId, Guid itemId, Guid? warehouseId,
        DateTime receiptDate, string grnNo, decimal quantity, decimal unitCost,
        Guid inventoryAccountId, Guid grniAccountId)
    {
        var value = Math.Round(quantity * unitCost, 6);
        var journal = new JournalEntry
        {
            CompanyId = companyId,
            EntryNo = "GRN-TEST-" + Guid.NewGuid().ToString("N")[..12],
            EntryDate = receiptDate,
            Source = JournalSource.Procurement,
            Reference = grnNo,
            Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new()
                {
                    GlAccountId = inventoryAccountId, Debit = value,
                    Currency = "USD", ExchangeRate = 1m, BaseDebit = value,
                    Narrative = "Inventory receipt"
                },
                new()
                {
                    GlAccountId = grniAccountId, Credit = value,
                    Currency = "USD", ExchangeRate = 1m, BaseCredit = value,
                    Narrative = "Goods received not invoiced"
                }
            }
        };
        var movement = new InventoryMovement
        {
            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
            MovementDate = receiptDate, MovementType = MovementType.GRN,
            Quantity = quantity, UnitCost = unitCost, Reference = grnNo,
            JournalEntryId = journal.Id
        };
        context.JournalEntries.Add(journal);
        context.InventoryMovements.Add(movement);
        return movement;
    }

    [PostgresFact]
    public async Task Contract_to_po_link_review_rejects_original_contract_preparer_and_executor()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, reviewContractPoLink: false);
        var events = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        var contractExecution = events.Single(x => x.EventType == "ProcurementContractExecuted");
        var contractDraft = events.Single(x => x.EventType == "ProcurementContractDraftRecorded");
        var amendmentExecution = events.Single(x => x.EventType == "ProcurementContractAmendmentExecuted");
        var amendmentProposal = events.Single(x => x.EventType == "ProcurementContractAmendmentProposed");
        var amendmentReview = events.Single(x => x.EventType == "ProcurementContractAmendmentReviewed");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
                true, "Approve financial linkage", "AUTH-LINK-REVIEW-PREPARER",
                contractDraft.ActorId, "contract-po-link-review-preparer"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
                true, "Approve financial linkage", "AUTH-LINK-REVIEW-EXECUTOR",
                contractExecution.ActorId, "contract-po-link-review-executor"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
                true, "Approve financial linkage", "AUTH-LINK-REVIEW-AMENDMENT-PREPARER",
                amendmentProposal.ActorId, "contract-po-link-review-amendment-preparer"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
                true, "Approve financial linkage", "AUTH-LINK-REVIEW-AMENDMENT-REVIEWER",
                amendmentReview.ActorId, "contract-po-link-review-amendment-reviewer"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
                true, "Approve financial linkage", "AUTH-LINK-REVIEW-AMENDMENT-EXECUTOR",
                amendmentExecution.ActorId, "contract-po-link-review-amendment-executor"));

        Assert.Empty(await scenario.Context.ProcurementLifecycleEvents.Where(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementContractPurchaseOrderLinkReviewed").ToListAsync());
    }

    [PostgresFact]
    public async Task Public_sector_procurement_links_and_change_orders_use_functional_currency_not_base_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: true, baseCurrency: "USD", functionalCurrency: "ZWG");

        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Functional-currency PO and commitment reconciled",
            "AUTH-FUNCTIONAL-CURRENCY-CHANGE-ORDER", scenario.ChangeOrderReviewerId,
            "po-change-functional-currency-review");

        await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-FUNCTIONAL-CURRENCY",
            "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CHANGE-FUNCTIONAL-CURRENCY",
            null, scenario.ChangeOrderExecutorId, "po-change-functional-currency-execute");

        scenario.Context.ChangeTracker.Clear();
        var company = await scenario.Context.Companies.SingleAsync(x => x.Id == scenario.CompanyId);
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);

        Assert.Equal("USD", company.BaseCurrency);
        Assert.Equal("ZWG", company.FunctionalCurrency);
        Assert.Equal("ZWG", po.Currency);
        Assert.Equal(120m, po.Total);
        Assert.Equal(120m, commitment.Amount);
        Assert.Equal(1, await scenario.Context.CommitmentLedgerEntries.CountAsync(x =>
            x.CommitmentId == scenario.CommitmentId && x.EventType == "Adjusted"));
    }

    [PostgresFact]
    public async Task Purchase_order_change_order_executes_against_latest_amendment_and_reconciles_commitment_atomically()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m, createChangeOrderProposal: true);
        var review = await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Line schedule and contract amendment reconciled", "PO-CO-REVIEW-AUTH-01",
            scenario.ChangeOrderReviewerId, "po-change-review-001");
        Assert.Equal("ProcurementPurchaseOrderChangeOrderReviewed", review.EventType);

        var executed = await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-ORDER-001",
            "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-001",
            null, scenario.ChangeOrderExecutorId, "po-change-execute-001");
        Assert.Equal("ProcurementPurchaseOrderChangeOrderExecuted", executed.EventType);

        var replay = await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-ORDER-001",
            "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-001",
            null, scenario.ChangeOrderExecutorId, "po-change-execute-001");
        Assert.Equal(executed.Id, replay.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
                scenario.ChangeOrderDocumentSha256, "DIFFERENT-SIGNED-PO-CHANGE",
                "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-001",
                null, scenario.ChangeOrderExecutorId, "po-change-execute-001"));

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        var ledger = await scenario.Context.CommitmentLedgerEntries
            .Where(x => x.CommitmentId == scenario.CommitmentId).OrderBy(x => x.Sequence).ToListAsync();
        var events = await scenario.Context.ProcurementLifecycleEvents
            .Where(x => x.TenderNoticeId == scenario.TenderNoticeId).OrderBy(x => x.Sequence).ToListAsync();

        Assert.Equal(120m, po.Total);
        Assert.Equal(PurchaseOrderStatus.Approved, po.Status);
        Assert.Single(po.Lines);
        Assert.Equal(12m, po.Lines.Single().QuantityOrdered);
        Assert.Equal(10m, po.Lines.Single().UnitCost);
        Assert.Equal(120m, po.Lines.Single().LineTotal);
        Assert.Equal(120m, commitment.Amount);
        Assert.Equal(0m, commitment.RealisedAmount);
        Assert.Equal(new[] { "Created", "Adjusted" }, ledger.Select(x => x.EventType));
        Assert.Equal(20m, ledger[1].AmountDelta);
        Assert.Equal(120m, ledger[1].OutstandingAmount);
        Assert.Equal(1, events.Count(x => x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted"));
        Assert.Empty(await scenario.Context.JournalEntries.ToListAsync());
        for (var i = 0; i < events.Count; i++)
        {
            Assert.Equal(i + 1, events[i].Sequence);
            if (i > 0) Assert.Equal(events[i - 1].EventHash, events[i].PreviousEventHash);
        }
    }

    [PostgresFact]
    public async Task Failed_budget_override_rolls_back_po_lines_total_and_commitment_together()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 110m, createChangeOrderProposal: true);
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Approved subject to available budget", "PO-CO-REVIEW-AUTH-02",
            scenario.ChangeOrderReviewerId, "po-change-review-002");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
                scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-ORDER-002",
                "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-002",
                null, scenario.ChangeOrderExecutorId, "po-change-execute-002"));

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        var ledger = await scenario.Context.CommitmentLedgerEntries
            .Where(x => x.CommitmentId == scenario.CommitmentId).OrderBy(x => x.Sequence).ToListAsync();
        var executedEvents = await scenario.Context.ProcurementLifecycleEvents
            .Where(x => x.TenderNoticeId == scenario.TenderNoticeId &&
                x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted").ToListAsync();

        Assert.Equal(100m, po.Total);
        Assert.Equal(10m, po.Lines.Single().QuantityOrdered);
        Assert.Equal(100m, commitment.Amount);
        Assert.Single(ledger);
        Assert.Equal("Created", ledger[0].EventType);
        Assert.Empty(executedEvents);
    }

    [PostgresFact]
    public async Task Exact_independent_budget_override_allows_and_records_a_change_order_increase()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 110m, createChangeOrderProposal: true);
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Independent review complete", "PO-CO-OVERRIDE-REVIEW",
            scenario.ChangeOrderReviewerId, "po-change-override-review");

        var approvalChain = new ApprovalChain
        {
            CompanyId = scenario.CompanyId, Name = "PO change-order budget override",
            EntityType = "PurchaseOrder", AmountThreshold = 20m, IsActive = true
        };
        var workflowId = Guid.NewGuid();
        var independentApproverId = Guid.NewGuid();
        scenario.Context.ApprovalChains.Add(approvalChain);
        scenario.Context.WorkflowRequests.Add(new WorkflowRequest
        {
            Id = workflowId, CompanyId = scenario.CompanyId,
            RequestType = "PublicSectorBudgetOverride", ReferenceTable = "PurchaseOrder",
            ReferenceId = scenario.PurchaseOrderId, SubmittedBy = scenario.ChangeOrderExecutorId,
            Amount = 20m, FundCentreId = await scenario.Context.Commitments
                .Where(x => x.Id == scenario.CommitmentId).Select(x => x.FundCentreId).SingleAsync(),
            Notes = "Align PO line schedule to executed contract amendment",
            Status = WorkflowStatus.Approved, ApprovalChainId = approvalChain.Id,
            Approvals = new List<WorkflowApproval>
            {
                new()
                {
                    CompanyId = scenario.CompanyId, Tier = 1, ApproverId = independentApproverId,
                    Approved = true, Comments = "Exact change-order increase approved"
                }
            }
        });
        await scenario.Context.SaveChangesAsync();

        await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-OVERRIDE",
            "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-OVERRIDE",
            workflowId, scenario.ChangeOrderExecutorId, "po-change-execute-override");

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        var adjustment = await scenario.Context.CommitmentLedgerEntries.SingleAsync(x =>
            x.CommitmentId == scenario.CommitmentId && x.EventType == "Adjusted");
        Assert.Equal(120m, po.Total);
        Assert.Equal(120m, po.Lines.Sum(x => x.LineTotal));
        Assert.Equal(120m, commitment.Amount);
        Assert.Equal(20m, adjustment.AmountDelta);
        Assert.Equal(120m, adjustment.OutstandingAmount);
    }

    [PostgresFact]
    public async Task Change_order_cannot_reprice_received_lines_or_reduce_ordered_quantity_below_receipts()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, addPartialReceipt: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
                scenario.LinkProposalEventId, scenario.PurchaseOrderId,
                new[] { new ProcurementPurchaseOrderChangeLine(
                    scenario.PurchaseOrderLineId, scenario.InventoryItemId, 12m, 11m) },
                "Reprice unreceived goods", scenario.ChangeOrderDocumentSha256,
                "PO-CO-AUTH-03", scenario.ChangeOrderProposerId, "po-change-propose-reprice"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
                scenario.LinkProposalEventId, scenario.PurchaseOrderId,
                new[] { new ProcurementPurchaseOrderChangeLine(
                    scenario.PurchaseOrderLineId, scenario.InventoryItemId, 4m, 10m) },
                "Reduce below received quantity", scenario.ChangeOrderDocumentSha256,
                "PO-CO-AUTH-04", scenario.ChangeOrderProposerId, "po-change-propose-below-received"));

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        Assert.Equal(PurchaseOrderStatus.Partial, po.Status);
        Assert.Equal(100m, po.Total);
        Assert.Equal(10m, po.Lines.Single().QuantityOrdered);
        Assert.Equal(5m, po.Lines.Single().QuantityReceived);
        Assert.Empty(await scenario.Context.ProcurementLifecycleEvents.Where(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementPurchaseOrderChangeOrderProposed").ToListAsync());
    }

    [PostgresFact]
    public async Task Concurrent_change_order_execution_retries_create_one_execution_and_one_commitment_movement()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m, createChangeOrderProposal: true);
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Independent review complete", "PO-CO-CONCURRENT-REVIEW",
            scenario.ChangeOrderReviewerId, "po-change-concurrent-review");

        await using var secondContext = db.NewContext(
            scenario.CompanyId, scenario.ChangeOrderExecutorId,
            await scenario.Context.Companies.Where(x => x.Id == scenario.CompanyId)
                .Select(x => x.TenantId).SingleAsync() ?? throw new InvalidOperationException("Tenant missing."));
        var firstTask = scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-CONCURRENT",
            "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-CONCURRENT",
            null, scenario.ChangeOrderExecutorId, "po-change-execute-concurrent");
        var secondTask = Lifecycle(secondContext, new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc))
            .ExecutePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
                scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-CONCURRENT",
                "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-CONCURRENT",
                null, scenario.ChangeOrderExecutorId, "po-change-execute-concurrent");

        var results = await Task.WhenAll(firstTask, secondTask);
        Assert.Equal(results[0].Id, results[1].Id);

        scenario.Context.ChangeTracker.Clear();
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        Assert.Equal(120m, commitment.Amount);
        Assert.Equal(1, await scenario.Context.CommitmentLedgerEntries.CountAsync(x =>
            x.CommitmentId == scenario.CommitmentId && x.EventType == "Adjusted"));
        Assert.Equal(1, await scenario.Context.ProcurementLifecycleEvents.CountAsync(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted"));
    }

    [PostgresFact]
    public async Task Contract_to_po_link_review_waits_for_the_shared_goods_receipt_purchase_order_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, reviewContractPoLink: false, createAmendment: false);

        var tenantId = await scenario.Context.Companies.Where(x => x.Id == scenario.CompanyId)
            .Select(x => x.TenantId).SingleAsync() ?? throw new InvalidOperationException("Tenant missing.");
        await using var lockContext = db.NewContext(scenario.CompanyId, Guid.NewGuid(), tenantId);
        var lockAcquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockHolder = lockContext.InTransactionAsync(async token =>
        {
            await lockContext.AcquireTransactionLockAsync(
                $"purchase-order:{scenario.CompanyId:N}:{scenario.PurchaseOrderId:N}", token);
            lockAcquired.TrySetResult(true);
            await releaseLock.Task.WaitAsync(token);
            return true;
        });

        await lockAcquired.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var independentReviewer = Guid.NewGuid();
        var review = scenario.Lifecycle.ReviewContractPurchaseOrderLinkAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.LinkProposalEventId,
            true, "Approved PO and executed contract independently reconciled",
            "AUTH-CONTRACT-PO-REVIEW-LOCK", independentReviewer,
            "contract-po-link-review-lock");
        try
        {
            await Task.Delay(150);
            Assert.False(review.IsCompleted);
        }
        finally
        {
            releaseLock.TrySetResult(true);
        }

        await lockHolder;
        var reviewed = await review;
        Assert.Equal("ProcurementContractPurchaseOrderLinkReviewed", reviewed.EventType);
        Assert.Equal(independentReviewer, reviewed.ActorId);
    }

    [PostgresFact]
    public async Task Change_order_execution_waits_for_the_shared_goods_receipt_purchase_order_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m, createChangeOrderProposal: true);
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Independent review complete", "PO-CO-RECEIPT-LOCK-REVIEW",
            scenario.ChangeOrderReviewerId, "po-change-receipt-lock-review");

        var tenantId = await scenario.Context.Companies.Where(x => x.Id == scenario.CompanyId)
            .Select(x => x.TenantId).SingleAsync() ?? throw new InvalidOperationException("Tenant missing.");
        await using var lockContext = db.NewContext(scenario.CompanyId, Guid.NewGuid(), tenantId);
        var lockAcquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockHolder = lockContext.InTransactionAsync(async token =>
        {
            // This is the exact lock used by SupplyChainService.ReceiveGoodsAsync.
            await lockContext.AcquireTransactionLockAsync(
                $"purchase-order:{scenario.CompanyId:N}:{scenario.PurchaseOrderId:N}", token);
            lockAcquired.TrySetResult(true);
            await releaseLock.Task.WaitAsync(token);
            return true;
        });

        await lockAcquired.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Task<ProcurementLifecycleEvent> execution;
        try
        {
            execution = scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
                scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-RECEIPT-LOCK",
                "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-RECEIPT-LOCK",
                null, scenario.ChangeOrderExecutorId, "po-change-execute-receipt-lock");
            await Task.Delay(150);
            Assert.False(execution.IsCompleted);
        }
        finally
        {
            releaseLock.TrySetResult(true);
        }

        await lockHolder;
        var executed = await execution;
        Assert.Equal("ProcurementPurchaseOrderChangeOrderExecuted", executed.EventType);

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        Assert.Equal(120m, po.Total);
        Assert.Equal(120m, po.Lines.Sum(x => x.LineTotal));
        Assert.Equal(120m, commitment.Amount);
    }

    [PostgresFact]
    public async Task Stale_po_snapshot_is_rejected_and_does_not_create_a_commitment_adjustment()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m, createChangeOrderProposal: true);
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Independent review complete", "PO-CO-STALE-REVIEW",
            scenario.ChangeOrderReviewerId, "po-change-stale-review");

        scenario.Context.ChangeTracker.Clear();
        var po = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        po.Lines.Single().UnitCost = 11m;
        po.Lines.Single().LineTotal = 110m;
        po.Total = 110m;
        await scenario.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
                scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-STALE",
                "Procurement Executive", "Accounting Officer", "AUTH-SIGN-PO-CO-STALE",
                null, scenario.ChangeOrderExecutorId, "po-change-execute-stale"));

        scenario.Context.ChangeTracker.Clear();
        Assert.Equal(100m, (await scenario.Context.Commitments.SingleAsync(x =>
            x.Id == scenario.CommitmentId)).Amount);
        Assert.Empty(await scenario.Context.CommitmentLedgerEntries.Where(x =>
            x.CommitmentId == scenario.CommitmentId && x.EventType == "Adjusted").ToListAsync());
        Assert.Empty(await scenario.Context.ProcurementLifecycleEvents.Where(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted").ToListAsync());
    }

    [PostgresFact]
    public async Task Change_order_cannot_reduce_commitment_below_realised_ap_amount()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, revisedContractValue: 50m, realisedAmount: 60m);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
                scenario.LinkProposalEventId, scenario.PurchaseOrderId,
                new[] { new ProcurementPurchaseOrderChangeLine(
                    scenario.PurchaseOrderLineId, scenario.InventoryItemId, 5m, 10m) },
                "Reduce below posted AP expenditure", scenario.ChangeOrderDocumentSha256,
                "PO-CO-REALISATION-AUTH", scenario.ChangeOrderProposerId,
                "po-change-propose-below-realised"));

        scenario.Context.ChangeTracker.Clear();
        var commitment = await scenario.Context.Commitments.SingleAsync(x => x.Id == scenario.CommitmentId);
        Assert.Equal(100m, commitment.Amount);
        Assert.Equal(60m, commitment.RealisedAmount);
        Assert.Empty(await scenario.Context.CommitmentLedgerEntries.Where(x =>
            x.CommitmentId == scenario.CommitmentId && x.EventType == "Adjusted").ToListAsync());
        Assert.Empty(await scenario.Context.ProcurementLifecycleEvents.Where(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementPurchaseOrderChangeOrderProposed").ToListAsync());
    }

    [PostgresFact]
    public async Task Original_contract_executor_cannot_propose_or_review_the_po_change_order()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var events = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        var originalContractExecutor = events.Single(x =>
            x.EventType == "ProcurementContractExecuted").ActorId;

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
                scenario.LinkProposalEventId, scenario.PurchaseOrderId,
                new[] { new ProcurementPurchaseOrderChangeLine(
                    scenario.PurchaseOrderLineId, scenario.InventoryItemId, 12m, 10m) },
                "Test separation from original contract execution", scenario.ChangeOrderDocumentSha256,
                "PO-CO-SEGREGATION-AUTH", originalContractExecutor,
                "po-change-propose-original-executor"));

        var proposal = await scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, scenario.PurchaseOrderId,
            new[] { new ProcurementPurchaseOrderChangeLine(
                scenario.PurchaseOrderLineId, scenario.InventoryItemId, 12m, 10m) },
            "Test independent reviewer", scenario.ChangeOrderDocumentSha256,
            "PO-CO-SEGREGATION-AUTH-2", scenario.ChangeOrderProposerId,
            "po-change-propose-independent");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
                "Original contract executor must not review", "PO-CO-SEGREGATION-REVIEW",
                originalContractExecutor, "po-change-review-original-executor"));

        Assert.Empty(await scenario.Context.ProcurementLifecycleEvents.Where(x =>
            x.TenderNoticeId == scenario.TenderNoticeId &&
            x.EventType == "ProcurementPurchaseOrderChangeOrderReviewed").ToListAsync());
    }

    [PostgresFact]
    public async Task Next_contract_amendment_is_blocked_until_the_previous_amendment_is_executed_against_its_linked_po()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m, createChangeOrderProposal: true);
        var events = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        var originalContractExecution = events.Single(x => x.EventType == "ProcurementContractExecuted");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposeContractAmendmentAsync(
                scenario.CompanyId, scenario.TenderNoticeId, originalContractExecution.Id,
                "AMENDMENT-CO-002", "Second amendment before PO reconciliation",
                new string('d', 64), 130m, new DateOnly(2029, 12, 31),
                "AUTH-CONTRACT-AMENDMENT-002", "SECURITY-REVALIDATION-002",
                Guid.NewGuid(), "contract-amendment-propose-too-early"));

        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "Reconcile first amendment to the linked PO", "PO-CO-REVIEW-BEFORE-NEXT-AMENDMENT",
            scenario.ChangeOrderReviewerId, "po-change-review-before-next-amendment");
        await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CHANGE-ORDER-BEFORE-NEXT-AMENDMENT",
            "Procurement Executive", "Accounting Officer", "AUTH-PO-CHANGE-BEFORE-NEXT-AMENDMENT",
            null, scenario.ChangeOrderExecutorId, "po-change-execute-before-next-amendment");

        var nextAmendment = await scenario.Lifecycle.ProposeContractAmendmentAsync(
            scenario.CompanyId, scenario.TenderNoticeId, originalContractExecution.Id,
            "AMENDMENT-CO-002", "Second amendment after PO reconciliation",
            new string('d', 64), 130m, new DateOnly(2029, 12, 31),
            "AUTH-CONTRACT-AMENDMENT-002", "SECURITY-REVALIDATION-002",
            Guid.NewGuid(), "contract-amendment-propose-after-po-sync");

        Assert.Equal("ProcurementContractAmendmentProposed", nextAmendment.EventType);
        var refreshedEvents = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        Assert.Contains(refreshedEvents, x => x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted");
        Assert.Contains(refreshedEvents, x => x.Id == nextAmendment.Id);
    }

    [PostgresFact]
    public async Task Award_publication_review_rejects_both_award_decision_maker_and_publication_recorder()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, reviewContractPoLink: false);
        var events = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        var award = events.Single(x => x.EventType == "TenderAwardFinalised");
        var publicationActor = Guid.NewGuid();
        var publication = await scenario.Lifecycle.RecordAwardPublicationAsync(
            scenario.CompanyId, scenario.TenderNoticeId,
            new DateTime(2027, 1, 3, 10, 0, 0, DateTimeKind.Utc),
            "Official website", "AWARD-PUBLICATION-CO-001",
            "PUBLICATION-EVIDENCE-CO-001", new string('e', 64),
            "https://example.invalid/award/CO-001", true,
            new DateTime(2027, 1, 3, 11, 0, 0, DateTimeKind.Utc),
            "AUTHORITY-SUBMISSION-CO-001", "AUTHORITY-RECEIPT-CO-001",
            publicationActor, "award-publication-co-001");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewAwardPublicationAsync(
                scenario.CompanyId, scenario.TenderNoticeId, publication.Id, true,
                "Publication evidence checked", "REVIEW-AUTHORITY-EVIDENCE-001",
                award.ActorId, "award-publication-review-award-actor"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewAwardPublicationAsync(
                scenario.CompanyId, scenario.TenderNoticeId, publication.Id, true,
                "Publication evidence checked", "REVIEW-AUTHORITY-EVIDENCE-002",
                publicationActor, "award-publication-review-publication-actor"));

        var reviewer = Guid.NewGuid();
        var review = await scenario.Lifecycle.ReviewAwardPublicationAsync(
            scenario.CompanyId, scenario.TenderNoticeId, publication.Id, true,
            "Publication and Authority-copy evidence independently verified",
            "REVIEW-AUTHORITY-EVIDENCE-003", reviewer,
            "award-publication-review-independent");
        Assert.Equal("ProcurementAwardPublicationReviewed", review.EventType);
        Assert.Equal(reviewer, review.ActorId);
        var status = await scenario.Lifecycle.GetAwardPublicationStatusAsync(
            scenario.CompanyId, scenario.TenderNoticeId);
        Assert.True(status.PublicationRecorded);
        Assert.True(status.IndependentlyReviewed);
        Assert.True(status.ReviewAccepted);
        Assert.True(status.IsLate);
        Assert.True(status.IsComplete);
    }

    [PostgresFact]
    public async Task Award_publication_deadline_monitor_is_idempotent_for_overdue_and_late_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var overdueScenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, reviewContractPoLink: false);
        var monitorTime = new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var firstOverdue = await overdueScenario.Lifecycle.MonitorAwardPublicationDeadlinesAsync(
            overdueScenario.CompanyId, monitorTime);
        var repeatedOverdue = await overdueScenario.Lifecycle.MonitorAwardPublicationDeadlinesAsync(
            overdueScenario.CompanyId, monitorTime);
        Assert.Equal(1, firstOverdue.Raised);
        Assert.Equal(1, firstOverdue.Overdue);
        Assert.Equal(0, firstOverdue.Late);
        Assert.Equal(0, repeatedOverdue.Raised);
        Assert.Equal(1, repeatedOverdue.AlreadyTracked);
        Assert.Equal(1, repeatedOverdue.Overdue);

        var lateScenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, reviewContractPoLink: false);
        var award = (await lateScenario.Lifecycle.GetEventsAsync(
            lateScenario.CompanyId, lateScenario.TenderNoticeId))
            .Single(x => x.EventType == "TenderAwardFinalised");
        await lateScenario.Lifecycle.RecordAwardPublicationAsync(
            lateScenario.CompanyId, lateScenario.TenderNoticeId,
            new DateTime(2027, 1, 3, 10, 0, 0, DateTimeKind.Utc),
            "Official website", "AWARD-PUBLICATION-LATE-001",
            "PUBLICATION-EVIDENCE-LATE-001", new string('f', 64),
            null, true, new DateTime(2027, 1, 3, 11, 0, 0, DateTimeKind.Utc),
            "AUTHORITY-SUBMISSION-LATE-001", "AUTHORITY-RECEIPT-LATE-001",
            Guid.NewGuid(), "award-publication-late-001");

        var firstLate = await lateScenario.Lifecycle.MonitorAwardPublicationDeadlinesAsync(
            lateScenario.CompanyId, monitorTime);
        var repeatedLate = await lateScenario.Lifecycle.MonitorAwardPublicationDeadlinesAsync(
            lateScenario.CompanyId, monitorTime);
        Assert.Equal(1, firstLate.Raised);
        Assert.Equal(0, firstLate.Overdue);
        Assert.Equal(1, firstLate.Late);
        Assert.Equal(0, repeatedLate.Raised);
        Assert.Equal(1, repeatedLate.AlreadyTracked);
        Assert.Equal(1, repeatedLate.Late);

        Assert.Empty(await lateScenario.Context.ControlExceptions.Where(x =>
            x.CompanyId == overdueScenario.CompanyId).ToListAsync());
    }


    [PostgresFact]
    public async Task Payment_milestones_support_an_executed_contract_without_any_amendment()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, createAmendment: false);
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "ORIGINAL-CONTRACT-MILESTONE", "Initial contract delivery",
            50m, "USD", new DateOnly(2027, 2, 1), Guid.NewGuid(), "original-contract-milestone");
        var review = await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
            "Original executed contract and linked PO reviewed", "AUTH-ORIGINAL-CONTRACT-MILESTONE",
            Guid.NewGuid(), "original-contract-milestone-review");

        Assert.Equal("ProcurementPaymentMilestoneReviewed", review.EventType);
        Assert.Equal("Approved", Assert.Single(await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId)).Status);
    }

    [PostgresFact]
    public async Task Payment_milestone_proposal_is_idempotent_and_appears_in_contract_schedule()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var actor = Guid.NewGuid();
        var due = new DateOnly(2027, 2, 1);
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-001", "Delivery and acceptance tranche",
            60m, "USD", due, actor, "milestone-propose-001");
        var replay = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-001", "Delivery and acceptance tranche",
            60m, "USD", due, actor, "milestone-propose-001");

        Assert.Equal(proposal.Id, replay.Id);
        var milestones = await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId);
        var milestone = Assert.Single(milestones);
        Assert.Equal(proposal.Id, milestone.ProposalEventId);
        Assert.Equal("MILESTONE-001", milestone.MilestoneReference);
        Assert.Equal(60m, milestone.Amount);
        Assert.Equal("USD", milestone.Currency);
        Assert.Equal("PendingReview", milestone.Status);
        var events = await scenario.Lifecycle.GetEventsAsync(scenario.CompanyId, scenario.TenderNoticeId);
        Assert.Single(events, x => x.EventType == "ProcurementPaymentMilestoneProposed");
    }

    [PostgresFact]
    public async Task Payment_milestone_schedule_reserves_pending_proposals_and_rejects_overcommitment()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var actor = Guid.NewGuid();
        await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-RESERVED", "First tranche",
            80m, "USD", new DateOnly(2027, 2, 1), actor, "milestone-reserve-001");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ProposePaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
                scenario.LinkProposalEventId, "MILESTONE-OVER", "Excess tranche",
                21m, "USD", new DateOnly(2027, 3, 1), Guid.NewGuid(), "milestone-over-001"));
        Assert.Contains("remaining contract/PO schedule capacity", ex.Message);
        Assert.Equal(80m, (await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId)).Sum(x => x.Amount));
    }

    [PostgresFact]
    public async Task Payment_milestone_requires_independent_one_time_review()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var preparer = Guid.NewGuid();
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REVIEW", "Reviewed tranche",
            100m, "USD", new DateOnly(2027, 2, 1), preparer, "milestone-review-propose");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
                "Approved", "AUTH-MILESTONE-REVIEW", preparer, "milestone-review-self"));

        var reviewer = Guid.NewGuid();
        var review = await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
            "Contract value and PO schedule reconciled", "AUTH-MILESTONE-REVIEW",
            reviewer, "milestone-review-001");
        Assert.Equal("ProcurementPaymentMilestoneReviewed", review.EventType);
        Assert.Equal(reviewer, review.ActorId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.ReviewPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
                "Second approval", "AUTH-MILESTONE-REVIEW-2",
                Guid.NewGuid(), "milestone-review-002"));
        Assert.Equal("Approved", Assert.Single(await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId)).Status);
    }

    [PostgresFact]
    public async Task Rejected_payment_milestone_does_not_consume_contract_schedule_capacity_with_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, baseCurrency: "USD", functionalCurrency: "ZWG");
        var proposer = Guid.NewGuid();
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REJECTED", "Rejected tranche",
            80m, "ZWG", new DateOnly(2027, 2, 1), proposer, "milestone-reject-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, false,
            "Unsupported deliverable", "AUTH-MILESTONE-REJECT",
            Guid.NewGuid(), "milestone-reject-review");

        var replacement = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REPLACEMENT", "Replacement tranche",
            100m, "ZWG", new DateOnly(2027, 3, 1), Guid.NewGuid(), "milestone-replacement");
        Assert.NotEqual(proposal.Id, replacement.Id);
        var milestones = await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId);
        Assert.Equal(new[] { "PendingReview", "Rejected" }, milestones.Select(x => x.Status).OrderBy(x => x));
    }

    [PostgresFact]
    public async Task Payment_milestone_cannot_be_certified_before_accepted_review()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-NO-CERT", "Unreviewed tranche",
            100m, "USD", new DateOnly(2027, 2, 1), Guid.NewGuid(), "milestone-no-cert-propose");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.CertifyPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, Guid.NewGuid(),
                "CERTIFICATION-EVIDENCE-001", Guid.NewGuid(), "milestone-no-certify"));
        Assert.Contains("not been independently reviewed", ex.Message);
    }


    [PostgresFact]
    public async Task Payment_milestone_rejects_repeated_item_short_acceptance_on_an_exact_po_line()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, addPartialReceipt: true, receiptQuantity: 7m);
        var receiptLine = await scenario.Context.GoodsReceiptLines.SingleAsync();
        var receipt = await scenario.Context.GoodsReceipts.SingleAsync(x => x.Id == receiptLine.GoodsReceiptId);
        var firstPoLine = await scenario.Context.PurchaseOrderLines.SingleAsync(x =>
            x.Id == scenario.PurchaseOrderLineId);
        var secondPoLine = new PurchaseOrderLine
        {
            PurchaseOrderId = scenario.PurchaseOrderId, InventoryItemId = scenario.InventoryItemId,
            QuantityOrdered = 10m, QuantityReceived = 3m, UnitCost = firstPoLine.UnitCost,
            LineTotal = 100m
        };
        var secondReceiptLine = new GoodsReceiptLine
        {
            GoodsReceiptId = receipt.Id, PurchaseOrderLineId = secondPoLine.Id,
            InventoryItemId = scenario.InventoryItemId, QuantityReceived = 3m,
            UnitCost = firstPoLine.UnitCost
        };
        scenario.Context.PurchaseOrderLines.Add(secondPoLine);
        scenario.Context.GoodsReceiptLines.Add(secondReceiptLine);
        var inventoryAccountId = await scenario.Context.InventoryItems
            .Where(x => x.Id == scenario.InventoryItemId).Select(x => x.AssetAccountId).SingleAsync();
        var grniAccountId = await scenario.Context.GlAccounts
            .Where(x => x.CompanyId == scenario.CompanyId && x.Code == "2105")
            .Select(x => x.Id).SingleAsync();
        var secondMovement = AddPostedGrnEvidence(scenario.Context, scenario.CompanyId,
            scenario.InventoryItemId, receipt.WarehouseId, receipt.ReceiptDate, receipt.GrnNo,
            3m, firstPoLine.UnitCost, inventoryAccountId, grniAccountId);
        secondReceiptLine.InventoryMovementId = secondMovement.Id;
        await scenario.Context.SaveChangesAsync();
        var receiptLines = await scenario.Context.GoodsReceiptLines
            .Where(x => x.GoodsReceiptId == receipt.Id).OrderBy(x => x.Id).ToListAsync();
        var acceptances = new ModifiedCashGoodsReceiptAcceptanceService(
            scenario.Context, new AuditService(scenario.Context));
        await acceptances.AcceptAsync(scenario.CompanyId, receiptLines.Single(x =>
            x.PurchaseOrderLineId == firstPoLine.Id).Id, 7m, 0m,
            "ACCEPT-PO-LINE-ONE", Guid.NewGuid());
        await acceptances.AcceptAsync(scenario.CompanyId, receiptLines.Single(x =>
            x.PurchaseOrderLineId == secondPoLine.Id).Id, 3m, 0m,
            "ACCEPT-PO-LINE-TWO", Guid.NewGuid());

        var supplier = new Supplier
        {
            CompanyId = scenario.CompanyId, Code = "MILESTONE-LINE-SUP",
            Name = "Line-level acceptance supplier", Currency = "USD", IsActive = true
        };
        scenario.Context.Suppliers.Add(supplier);
        var expenseAccountId = await scenario.Context.GlAccounts.Select(x => x.Id).FirstAsync();
        var invoice = new ApInvoice
        {
            CompanyId = scenario.CompanyId, InvoiceNo = "PINV-LINE-ACCEPTANCE",
            SupplierId = supplier.Id, InvoiceDate = new DateTime(2026, 12, 12),
            DueDate = new DateTime(2027, 1, 11), Currency = "USD", ExchangeRate = 1m,
            Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
            PurchaseOrderId = scenario.PurchaseOrderId, MatchStatus = "Matched",
            CreatedBy = Guid.NewGuid()
        };
        scenario.Context.ApInvoices.Add(invoice);
        scenario.Context.ApInvoiceLines.AddRange(
            new ApInvoiceLine
            {
                ApInvoiceId = invoice.Id, Description = "Overclaimed first repeated-item PO line",
                InventoryItemId = scenario.InventoryItemId, PurchaseOrderLineId = firstPoLine.Id,
                Quantity = 8m, UnitCost = 10m, LineSubtotal = 80m, LineTotal = 80m,
                GlAccountId = expenseAccountId
            },
            new ApInvoiceLine
            {
                ApInvoiceId = invoice.Id, Description = "Underclaimed second repeated-item PO line",
                InventoryItemId = scenario.InventoryItemId, PurchaseOrderLineId = secondPoLine.Id,
                Quantity = 2m, UnitCost = 10m, LineSubtotal = 20m, LineTotal = 20m,
                GlAccountId = expenseAccountId
            });
        await scenario.Context.SaveChangesAsync();

        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-EXACT-LINE", "Repeated-item exact line acceptance",
            100m, "USD", new DateOnly(2027, 1, 15), Guid.NewGuid(), "milestone-exact-line-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
            "Review exact PO-line acceptance", "AUTH-MILESTONE-EXACT-LINE",
            Guid.NewGuid(), "milestone-exact-line-review");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.CertifyPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
                "EXACT-LINE-ACCEPTANCE-EVIDENCE", Guid.NewGuid(), "milestone-exact-line-certify"));
        Assert.Contains("exceeds independently accepted quantity", error.Message);
        Assert.Contains(firstPoLine.Id.ToString(), error.Message);
    }

    [PostgresFact]
    public async Task Accepted_payment_milestone_certifies_only_a_posted_three_way_matched_invoice_with_independent_receipt_acceptance()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false, addPartialReceipt: true, receiptQuantity: 7m);
        var invoicePreparer = Guid.NewGuid();
        var receiptAcceptor = Guid.NewGuid();
        var milestonePreparer = Guid.NewGuid();
        var milestoneReviewer = Guid.NewGuid();
        var certifier = Guid.NewGuid();

        var receiptLine = await scenario.Context.GoodsReceiptLines.SingleAsync();
        await new ModifiedCashGoodsReceiptAcceptanceService(
            scenario.Context, new AuditService(scenario.Context)).AcceptAsync(
                scenario.CompanyId, receiptLine.Id, receiptLine.QuantityReceived, 0m,
                "INDEPENDENT-INSPECTION-ACCEPTANCE-001", receiptAcceptor);

        var supplier = new Supplier
        {
            CompanyId = scenario.CompanyId, Code = "MILESTONE-SUP-001",
            Name = "Milestone Test Supplier", Currency = "USD", IsActive = true
        };
        scenario.Context.Suppliers.Add(supplier);
        await scenario.Context.SaveChangesAsync();
        var expenseAccountId = await scenario.Context.GlAccounts.Select(x => x.Id).FirstAsync();
        var invoice = new ApInvoice
        {
            CompanyId = scenario.CompanyId, InvoiceNo = "PINV-MILESTONE-001",
            SupplierId = supplier.Id, InvoiceDate = new DateTime(2026, 12, 12),
            DueDate = new DateTime(2027, 1, 11), Currency = "USD", ExchangeRate = 1m,
            Subtotal = 50m, Total = 50m, Outstanding = 50m, Status = InvoiceStatus.Posted,
            PurchaseOrderId = scenario.PurchaseOrderId, MatchStatus = "Matched",
            CreatedBy = invoicePreparer
        };
        scenario.Context.ApInvoices.Add(invoice);
        scenario.Context.ApInvoiceLines.Add(new ApInvoiceLine
        {
            ApInvoiceId = invoice.Id, Description = "Accepted goods",
            InventoryItemId = scenario.InventoryItemId, Quantity = 5m, UnitCost = 10m,
            LineSubtotal = 50m, LineTotal = 50m, GlAccountId = expenseAccountId
        });
        await scenario.Context.SaveChangesAsync();

        var audit = new AuditService(scenario.Context);
        var settings = new SettingsService(scenario.Context);
        var governance = new GovernanceService(scenario.Context, audit, settings);
        var matchService = new ApMatchService(scenario.Context, settings, audit, governance);
        var apService = new ApService(scenario.Context,
            new GlPostingService(scenario.Context, audit, new JournalControlOptions()),
            matchService, new PublicSectorService(scenario.Context, audit));
        var apControls = new ApControlsService(scenario.Context, apService, governance, settings, audit);

        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-CERT-001", "Accepted goods delivery",
            70m, "USD", new DateOnly(2027, 1, 15), milestonePreparer, "milestone-cert-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
            "Delivery evidence and AP claim reconciled", "AUTH-MILESTONE-CERT-REVIEW",
            milestoneReviewer, "milestone-cert-review");

        // An acceptance record alone is not enough: certification must retain the
        // exact GRN movement and its posted inventory journal as the source evidence.
        var sourceMovementId = receiptLine.InventoryMovementId;
        receiptLine.InventoryMovementId = null;
        await scenario.Context.SaveChangesAsync();
        var brokenGrn = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.CertifyPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
                "PAYMENT-CERTIFICATE-BROKEN-GRN", certifier, "milestone-certify-broken-grn"));
        Assert.Contains("No independently accepted goods receipt", brokenGrn.Message);
        receiptLine.InventoryMovementId = sourceMovementId;
        await scenario.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            apControls.ValidatePaymentAsync(scenario.CompanyId, supplier.Id,
                new Dictionary<Guid, decimal> { [invoice.Id] = 1m }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            apService.PayAndAllocateAsync(scenario.CompanyId, supplier.Id, new DateTime(2027, 1, 20),
                "USD", 1m, PaymentMethod.BankTransfer, Guid.NewGuid(), Guid.NewGuid(),
                new Dictionary<Guid, decimal> { [invoice.Id] = 1m }));

        var paymentBlocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
                scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, invoice.Id, invoice.Total));
        Assert.Contains("not fully certified", paymentBlocked.Message);
        await ProcurementPaymentMilestoneGuard.EnsureInvoiceNotCertifiedForReversalAsync(
            scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, invoice.Id);

        var certified = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-001", certifier, "milestone-certify-001");
        var replay = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-001", certifier, "milestone-certify-001");

        Assert.Equal("ProcurementPaymentMilestoneCertified", certified.EventType);
        Assert.Equal(certified.Id, replay.Id);
        await ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
            scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, invoice.Id, invoice.Total);
        var reversalBlocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProcurementPaymentMilestoneGuard.EnsureInvoiceNotCertifiedForReversalAsync(
                scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, invoice.Id));
        Assert.Contains("active procurement payment-milestone certification", reversalBlocked.Message);
        var currencyMismatch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            apService.PayAndAllocateAsync(scenario.CompanyId, supplier.Id, new DateTime(2027, 1, 20),
                "EUR", 1m, PaymentMethod.BankTransfer, Guid.NewGuid(), Guid.NewGuid(),
                new Dictionary<Guid, decimal> { [invoice.Id] = 1m }));
        Assert.Contains("no posted source journal", currencyMismatch.Message, StringComparison.OrdinalIgnoreCase);
        await apControls.ValidatePaymentAsync(scenario.CompanyId, supplier.Id,
            new Dictionary<Guid, decimal> { [invoice.Id] = 1m });
        var milestone = Assert.Single(await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId));
        Assert.Equal("PartiallyCertified", milestone.Status);
        Assert.Equal(new[] { invoice.Id }, milestone.ApInvoiceIds);
        Assert.Equal(50m, milestone.CertifiedAmount);

        var secondInvoice = new ApInvoice
        {
            CompanyId = scenario.CompanyId, InvoiceNo = "PINV-MILESTONE-002",
            SupplierId = supplier.Id, InvoiceDate = new DateTime(2026, 12, 13),
            DueDate = new DateTime(2027, 1, 12), Currency = "USD", ExchangeRate = 1m,
            Subtotal = 20m, Total = 20m, Outstanding = 20m, Status = InvoiceStatus.Posted,
            PurchaseOrderId = scenario.PurchaseOrderId, MatchStatus = "Matched",
            CreatedBy = invoicePreparer
        };
        scenario.Context.ApInvoices.Add(secondInvoice);
        scenario.Context.ApInvoiceLines.Add(new ApInvoiceLine
        {
            ApInvoiceId = secondInvoice.Id, Description = "Remaining accepted goods",
            InventoryItemId = scenario.InventoryItemId, Quantity = 2m, UnitCost = 10m,
            LineSubtotal = 20m, LineTotal = 20m, GlAccountId = expenseAccountId
        });
        await scenario.Context.SaveChangesAsync();
        var secondInvoiceBlocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
                scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, secondInvoice.Id, secondInvoice.Total));
        Assert.Contains("not fully certified", secondInvoiceBlocked.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            apControls.ValidatePaymentAsync(scenario.CompanyId, supplier.Id,
                new Dictionary<Guid, decimal> { [secondInvoice.Id] = 1m }));
        var secondCertification = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, secondInvoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-002", certifier, "milestone-certify-002");
        Assert.Equal("ProcurementPaymentMilestoneCertified", secondCertification.EventType);
        await ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
            scenario.Context, scenario.CompanyId, scenario.PurchaseOrderId, secondInvoice.Id, secondInvoice.Total);
        await apControls.ValidatePaymentAsync(scenario.CompanyId, supplier.Id,
            new Dictionary<Guid, decimal> { [secondInvoice.Id] = 1m });

        milestone = Assert.Single(await scenario.Lifecycle.GetPaymentMilestonesAsync(
            scenario.CompanyId, scenario.TenderNoticeId));
        Assert.Equal("Certified", milestone.Status);
        Assert.Equal(new[] { invoice.Id, secondInvoice.Id }, milestone.ApInvoiceIds);
        Assert.Equal(70m, milestone.CertifiedAmount);

        var secondProposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-CERT-002", "Second accepted goods delivery",
            30m, "USD", new DateOnly(2027, 2, 15), Guid.NewGuid(), "milestone-cert-propose-002");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondProposal.Id, true,
            "Second tranche approved", "AUTH-MILESTONE-CERT-REVIEW-002",
            Guid.NewGuid(), "milestone-cert-review-002");
        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            scenario.Lifecycle.CertifyPaymentMilestoneAsync(
                scenario.CompanyId, scenario.TenderNoticeId, secondProposal.Id, secondInvoice.Id,
                "DUPLICATE-INVOICE-CERTIFICATION", Guid.NewGuid(), "milestone-certify-duplicate"));
        Assert.Contains("already been certified", duplicate.Message);
    }

    [PostgresFact]
    public async Task A_purchase_order_can_have_sequential_change_orders_for_successive_contract_amendments()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: true);

        // Execute the PO change order for the first contract amendment.
        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            true, "First amendment and PO schedule independently reconciled",
            "AUTH-PO-CO-FIRST-REVIEW", scenario.ChangeOrderReviewerId,
            "po-change-first-review");
        await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ChangeOrderProposalEventId,
            scenario.ChangeOrderDocumentSha256, "SIGNED-PO-CO-FIRST",
            "Procurement Executive", "Accounting Officer", "AUTH-PO-CO-FIRST-SIGN",
            null, scenario.ChangeOrderExecutorId, "po-change-first-execute");

        scenario.Context.ChangeTracker.Clear();
        var firstPo = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        Assert.Equal(120m, firstPo.Total);
        Assert.Equal(12m, firstPo.Lines.Single().QuantityOrdered);
        Assert.Equal(120m, (await scenario.Context.Commitments.SingleAsync(
            x => x.Id == scenario.CommitmentId)).Amount);

        var events = await scenario.Lifecycle.GetEventsAsync(
            scenario.CompanyId, scenario.TenderNoticeId);
        var originalContract = Assert.Single(events, x => x.EventType == "ProcurementContractExecuted");

        // Propose and execute a second amendment against the original executed contract.
        var secondAmendmentDigest = new string('d', 64);
        var amendmentProposer = Guid.NewGuid();
        var amendmentReviewer = Guid.NewGuid();
        var amendmentExecutor = Guid.NewGuid();
        var secondAmendment = await scenario.Lifecycle.ProposeContractAmendmentAsync(
            scenario.CompanyId, scenario.TenderNoticeId, originalContract.Id,
            "AMENDMENT-CO-002", "Approved additional delivery scope",
            secondAmendmentDigest, 140m, new DateOnly(2029, 12, 31),
            "AUTH-CONTRACT-AMENDMENT-002", "AUTH-SECURITY-REVALIDATION-002",
            amendmentProposer, "contract-amendment-second-propose");
        await scenario.Lifecycle.ReviewContractAmendmentAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondAmendment.Id, true,
            "Second amendment value and security revalidation independently checked",
            "AUTH-CONTRACT-AMENDMENT-002-REVIEW", amendmentReviewer,
            "contract-amendment-second-review");
        var secondAmendmentExecution = await scenario.Lifecycle.ExecuteContractAmendmentAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondAmendment.Id,
            secondAmendmentDigest, "SIGNED-CONTRACT-AMENDMENT-002",
            "Authorised Signatory", "Accounting Officer",
            "AUTH-CONTRACT-AMENDMENT-002-SIGN", amendmentExecutor,
            "contract-amendment-second-execute");
        Assert.Equal("ProcurementContractAmendmentExecuted", secondAmendmentExecution.EventType);

        // A completed change order on this PO for amendment one must not block amendment two.
        var secondProposer = Guid.NewGuid();
        var secondReviewer = Guid.NewGuid();
        var secondExecutor = Guid.NewGuid();
        const string secondChangeOrderDigest =
            "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";
        var secondProposal = await scenario.Lifecycle.ProposePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondAmendmentExecution.Id,
            scenario.LinkProposalEventId, scenario.PurchaseOrderId,
            new[] { new ProcurementPurchaseOrderChangeLine(
                scenario.PurchaseOrderLineId, scenario.InventoryItemId, 14m, 10m) },
            "Reconcile the PO schedule to the second executed contract amendment",
            secondChangeOrderDigest, "AUTH-PO-CO-SECOND",
            secondProposer, "po-change-second-propose");
        Assert.Equal("ProcurementPurchaseOrderChangeOrderProposed", secondProposal.EventType);

        await scenario.Lifecycle.ReviewPurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondProposal.Id, true,
            "Second amendment and PO commitment independently reconciled",
            "AUTH-PO-CO-SECOND-REVIEW", secondReviewer,
            "po-change-second-review");
        var secondExecution = await scenario.Lifecycle.ExecutePurchaseOrderChangeOrderAsync(
            scenario.CompanyId, scenario.TenderNoticeId, secondProposal.Id,
            secondChangeOrderDigest, "SIGNED-PO-CO-SECOND",
            "Procurement Executive", "Accounting Officer", "AUTH-PO-CO-SECOND-SIGN",
            null, secondExecutor, "po-change-second-execute");
        Assert.Equal("ProcurementPurchaseOrderChangeOrderExecuted", secondExecution.EventType);

        scenario.Context.ChangeTracker.Clear();
        var finalPo = await scenario.Context.PurchaseOrders.Include(x => x.Lines)
            .SingleAsync(x => x.Id == scenario.PurchaseOrderId);
        var finalCommitment = await scenario.Context.Commitments.SingleAsync(
            x => x.Id == scenario.CommitmentId);
        Assert.Equal(140m, finalPo.Total);
        Assert.Equal(14m, finalPo.Lines.Single().QuantityOrdered);
        Assert.Equal(140m, finalPo.Lines.Sum(x => x.LineTotal));
        Assert.Equal(140m, finalCommitment.Amount);
        Assert.Equal(0m, finalCommitment.RealisedAmount);

        var ledger = await scenario.Context.CommitmentLedgerEntries
            .Where(x => x.CommitmentId == scenario.CommitmentId)
            .OrderBy(x => x.Sequence).ToListAsync();
        Assert.Equal(new[] { "Created", "Adjusted", "Adjusted" },
            ledger.Select(x => x.EventType));
        Assert.Equal(new[] { 20m, 20m }, ledger.Skip(1).Select(x => x.AmountDelta));
        Assert.Equal(140m, ledger[^1].OutstandingAmount);

        var allEvents = await scenario.Lifecycle.GetEventsAsync(
            scenario.CompanyId, scenario.TenderNoticeId);
        Assert.Equal(2, allEvents.Count(x =>
            x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted"));
    }

    private sealed record Scenario(
        ApexErpDbContext Context,
        ProcurementLifecycleService Lifecycle,
        Guid CompanyId,
        Guid TenderNoticeId,
        Guid PurchaseOrderId,
        Guid PurchaseOrderLineId,
        Guid InventoryItemId,
        Guid CommitmentId,
        Guid ContractBasisEventId,
        Guid LinkProposalEventId,
        Guid ChangeOrderProposalEventId,
        Guid ChangeOrderProposerId,
        Guid ChangeOrderReviewerId,
        Guid ChangeOrderExecutorId,
        string ChangeOrderDocumentSha256);

    private static async Task<Scenario> CreateScenarioAsync(
        TestDb db, decimal appropriationAmount, bool createChangeOrderProposal,
        bool addPartialReceipt = false, decimal revisedContractValue = 120m,
        decimal realisedAmount = 0m, bool reviewContractPoLink = true, bool createAmendment = true, decimal receiptQuantity = 5m,
        string baseCurrency = "USD", string functionalCurrency = "USD")
    {
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var poId = Guid.NewGuid();
        var poLineId = Guid.NewGuid();
        var inventoryItemId = Guid.NewGuid();
        var tenderId = Guid.NewGuid();
        var bidId = Guid.NewGuid();
        var calendarCreator = Guid.NewGuid();
        var calendarApprover = Guid.NewGuid();
        var awardActor = Guid.NewGuid();
        var noticeActor = Guid.NewGuid();
        var contractPreparer = Guid.NewGuid();
        var securityVerifier = Guid.NewGuid();
        var contractExecutor = Guid.NewGuid();
        var linkProposer = Guid.NewGuid();
        var linkReviewer = Guid.NewGuid();
        var amendmentProposer = Guid.NewGuid();
        var amendmentReviewer = Guid.NewGuid();
        var amendmentExecutor = Guid.NewGuid();
        var changeOrderProposer = Guid.NewGuid();
        var changeOrderReviewer = Guid.NewGuid();
        var changeOrderExecutor = Guid.NewGuid();

        await using (var setup = db.NewContext(null))
        {
            setup.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "PO Change Order Tenant"
            });
            setup.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "PO Change Order MDA",
                BaseCurrency = baseCurrency, FunctionalCurrency = functionalCurrency
            });
            await setup.SaveChangesAsync();
        }

        var context = db.NewContext(companyId, userId, tenantId);
        var audit = new AuditService(context);
        var assetAccount = new GlAccount
        {
            CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset
        };
        var cogsAccount = new GlAccount
        {
            CompanyId = companyId, Code = "5000", Name = "Cost of Sales", Type = GlAccountType.Expense
        };
        var grniAccount = new GlAccount
        {
            CompanyId = companyId, Code = "2105", Name = "Goods received not invoiced", Type = GlAccountType.Liability
        };
        context.GlAccounts.AddRange(assetAccount, cogsAccount, grniAccount);
        var item = new InventoryItem
        {
            Id = inventoryItemId, CompanyId = companyId, Sku = "CO-ITEM-01",
            Name = "Change Order Item", UnitOfMeasure = "EA",
            AssetAccountId = assetAccount.Id, CogsAccountId = cogsAccount.Id, IsActive = true
        };
        var vendor = new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "CO-VENDOR",
            Name = "Change Order Vendor", Currency = functionalCurrency, IsApproved = true,
            TaxClearanceValidTo = new DateTime(2027, 12, 31),
            RegistrationValidTo = new DateTime(2027, 12, 31)
        };
        var fundCentre = new FundCentre
        {
            Id = fundCentreId, CompanyId = companyId, Code = "CO-VOTE",
            Name = "Change Order Vote", Level = FundCentreLevel.Vote,
            FinancialYear = 2026, AppropriationAmount = appropriationAmount
        };
        var po = new PurchaseOrder
        {
            Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-CHANGE-001",
            IssueDate = new DateTime(2026, 12, 1), Status = PurchaseOrderStatus.Approved,
            Total = 100m, Currency = functionalCurrency, FundCentreId = fundCentreId,
            ApprovedBy = Guid.NewGuid()
        };
        po.Lines.Add(new PurchaseOrderLine
        {
            Id = poLineId, PurchaseOrderId = poId, InventoryItemId = inventoryItemId,
            QuantityOrdered = 10m, QuantityReceived = 0m, UnitCost = 10m, LineTotal = 100m
        });
        var tender = new TenderNotice
        {
            Id = tenderId, CompanyId = companyId, TenderNo = "TND-CO-001",
            Title = "Supply of Change Order Items", SubmissionDeadline = new DateTime(2026, 11, 30),
            Status = TenderStatus.Awarded, AwardedVendorId = vendorId,
            AwardJustification = "Highest evaluated responsive bid"
        };
        var bid = new TenderBid
        {
            Id = bidId, CompanyId = companyId, TenderNoticeId = tenderId, VendorId = vendorId,
            PriceAmount = 100m, TechnicalScore = 90m, LocalContentScore = 90m,
            PriceScore = 90m, TotalScore = 90m, SubmittedAt = new DateTime(2026, 11, 29)
        };
        context.InventoryItems.Add(item);
        context.Vendors.Add(vendor);
        context.FundCentres.Add(fundCentre);
        context.PurchaseOrders.Add(po);
        context.TenderNotices.Add(tender);
        context.TenderBids.Add(bid);
        await context.SaveChangesAsync();

        var publicSector = new PublicSectorService(context, audit);
        var commitment = await publicSector.CommitAsync(companyId, fundCentreId, poId,
            100m, false, null, userId);
        if (realisedAmount > 0m)
            await publicSector.RealiseCommitmentAsync(companyId, commitment.Id, realisedAmount,
                sourceReference: "AP:CHANGE-ORDER-TEST-REALISATION");
        var calendarService = new ZimbabweProcurementCalendarService(context, audit);
        await calendarService.Create2026DraftAsync(companyId, calendarCreator);
        await calendarService.ApproveAsync(companyId, 2026, 1, calendarApprover);

        var noticeClock = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var noticeLifecycle = new ProcurementLifecycleService(context, calendarService, audit,
            () => noticeClock, publicSector);
        await noticeLifecycle.RecordTenderAwardFinalisedAsync(companyId, tenderId, bidId, vendorId,
            Guid.NewGuid(), "Approved award decision", awardActor,
            occurredAtUtc: new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc));
        await noticeLifecycle.IssueProposedAwardNoticeAsync(companyId, tenderId, bidId,
            "NOTICE-CO-001", new[]
            {
                new ProposedAwardRecipient(vendorId, "vendor@example.com",
                    "DELIVERY-EVIDENCE-CO-001", "Delivered")
            }, noticeActor, "award-notice-co-001");

        var lifecycle = new ProcurementLifecycleService(context, calendarService, audit,
            () => new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc), publicSector);
        var originalContractDigest = new string('a', 64);
        var draft = await lifecycle.RecordContractDraftAsync(companyId, tenderId, bidId,
            "CONTRACT-CO-001", 1, originalContractDigest, 100m, functionalCurrency,
            new DateOnly(2026, 12, 2), new DateOnly(2027, 12, 31), 10m,
            contractPreparer, "contract-draft-co-001");
        await lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId, draft.Id,
            "Bank Guarantee", "BG-CO-001", "Test Bank", 10m, functionalCurrency,
            new DateOnly(2027, 12, 31), "SECURITY-EVIDENCE-CO-001",
            securityVerifier, "security-verify-co-001");
        var issuerVerifier = Guid.NewGuid();
        await lifecycle.RecordPerformanceSecurityIssuerVerificationAsync(companyId, tenderId, draft.Id,
            "BG-CO-001", "Test Bank", "Telephone", "Bank officer",
            "ISSUER-CALL-LOG-CO-001", issuerVerifier, "issuer-confirmation-co-001");
        var executedContract = await lifecycle.ExecuteContractAsync(companyId, tenderId, draft.Id,
            originalContractDigest, "SIGNED-CONTRACT-CO-001", "Accounting Officer",
            "Accounting Officer", "AUTH-CONTRACT-CO-001", contractExecutor, "contract-execute-co-001");

        var link = await lifecycle.ProposeContractPurchaseOrderLinkAsync(companyId, tenderId,
            executedContract.Id, poId, "AUTH-CONTRACT-PO-LINK-001", linkProposer, "contract-po-link-co-001");
        if (reviewContractPoLink)
            await lifecycle.ReviewContractPurchaseOrderLinkAsync(companyId, tenderId, link.Id, true,
                "PO and executed contract reconcile", "AUTH-CONTRACT-PO-REVIEW-001",
                linkReviewer, "contract-po-link-review-co-001");

        var contractBasisEventId = executedContract.Id;
        var executedAmendmentEventId = Guid.Empty;
        if (createAmendment)
        {
            var amendmentDigest = new string('b', 64);
            var amendment = await lifecycle.ProposeContractAmendmentAsync(companyId, tenderId,
                executedContract.Id, "AMENDMENT-CO-001", "Approved additional scope",
                amendmentDigest, revisedContractValue, new DateOnly(2028, 12, 31),
                "AUTH-CONTRACT-AMENDMENT-001", "SECURITY-REVALIDATION-001",
                amendmentProposer, "contract-amendment-propose-co-001");
            await lifecycle.ReviewContractAmendmentAsync(companyId, tenderId, amendment.Id, true,
                "Amendment scope and value reviewed", "AUTH-AMENDMENT-REVIEW-001",
                amendmentReviewer, "contract-amendment-review-co-001");
            var executedAmendment = await lifecycle.ExecuteContractAmendmentAsync(companyId, tenderId,
                amendment.Id, amendmentDigest, "SIGNED-AMENDMENT-CO-001",
                "Accounting Officer", "Accounting Officer", "AUTH-AMENDMENT-SIGN-001",
                amendmentExecutor, "contract-amendment-execute-co-001");
            executedAmendmentEventId = executedAmendment.Id;
            contractBasisEventId = executedAmendment.Id;
        }

        if (addPartialReceipt)
        {
            var warehouse = new Warehouse { CompanyId = companyId, Code = "CO-WH", Name = "Receipt warehouse" };
            context.Warehouses.Add(warehouse);
            var receipt = new GoodsReceipt
            {
                CompanyId = companyId, WarehouseId = warehouse.Id, GrnNo = "GRN-CO-001", PurchaseOrderId = poId,
                ReceiptDate = new DateTime(2026, 12, 10)
            };
            var receiptLine = new GoodsReceiptLine
            {
                PurchaseOrderLineId = poLineId, InventoryItemId = inventoryItemId,
                QuantityReceived = receiptQuantity, UnitCost = 10m,
                CreatedBy = Guid.NewGuid()
            };
            receipt.Lines.Add(receiptLine);
            context.GoodsReceipts.Add(receipt);
            var movement = AddPostedGrnEvidence(context, companyId, inventoryItemId,
                receipt.WarehouseId, receipt.ReceiptDate, receipt.GrnNo, receiptQuantity, 10m,
                assetAccount.Id, grniAccount.Id);
            receiptLine.InventoryMovementId = movement.Id;
            var line = await context.PurchaseOrderLines.SingleAsync(x => x.Id == poLineId);
            line.QuantityReceived = receiptQuantity;
            po.Status = PurchaseOrderStatus.Partial;
            await context.SaveChangesAsync();
        }

        var changeOrderDigest = new string('c', 64);
        var changeOrderProposalEventId = Guid.Empty;
        if (createChangeOrderProposal)
        {
            if (executedAmendmentEventId == Guid.Empty)
                throw new InvalidOperationException("A change-order scenario requires an executed contract amendment.");
            var proposal = await lifecycle.ProposePurchaseOrderChangeOrderAsync(companyId, tenderId,
                executedAmendmentEventId, link.Id, poId,
                new[] { new ProcurementPurchaseOrderChangeLine(poLineId, inventoryItemId, revisedContractValue / 10m, 10m) },
                "Align PO line schedule to executed contract amendment", changeOrderDigest,
                "AUTH-PO-CHANGE-ORDER-001", changeOrderProposer, "po-change-propose-001");
            changeOrderProposalEventId = proposal.Id;
        }

        return new Scenario(context, lifecycle, companyId, tenderId, poId, poLineId,
            inventoryItemId, commitment.Id, contractBasisEventId, link.Id,
            changeOrderProposalEventId, changeOrderProposer, changeOrderReviewer,
            changeOrderExecutor, changeOrderDigest);
    }
}
