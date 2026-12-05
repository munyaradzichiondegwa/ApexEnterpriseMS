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
        Assert.Single(events.Where(x => x.EventType == "ProcurementPaymentMilestoneProposed"));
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
    public async Task Rejected_payment_milestone_does_not_consume_contract_schedule_capacity()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var proposer = Guid.NewGuid();
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REJECTED", "Rejected tranche",
            80m, "USD", new DateOnly(2027, 2, 1), proposer, "milestone-reject-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, false,
            "Unsupported deliverable", "AUTH-MILESTONE-REJECT",
            Guid.NewGuid(), "milestone-reject-review");

        var replacement = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REPLACEMENT", "Replacement tranche",
            100m, "USD", new DateOnly(2027, 3, 1), Guid.NewGuid(), "milestone-replacement");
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
    public async Task Accepted_payment_milestone_certifies_only_a_posted_three_way_matched_invoice_with_independent_receipt_acceptance()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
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
        Assert.Single(events.Where(x => x.EventType == "ProcurementPaymentMilestoneProposed"));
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
    public async Task Rejected_payment_milestone_does_not_consume_contract_schedule_capacity()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            createChangeOrderProposal: false);
        var proposer = Guid.NewGuid();
        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REJECTED", "Rejected tranche",
            80m, "USD", new DateOnly(2027, 2, 1), proposer, "milestone-reject-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, false,
            "Unsupported deliverable", "AUTH-MILESTONE-REJECT",
            Guid.NewGuid(), "milestone-reject-review");

        var replacement = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-REPLACEMENT", "Replacement tranche",
            100m, "USD", new DateOnly(2027, 3, 1), Guid.NewGuid(), "milestone-replacement");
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
    public async Task Accepted_payment_milestone_certifies_only_a_posted_three_way_matched_invoice_with_independent_receipt_acceptance()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await CreateScenarioAsync(db, appropriationAmount: 1_000m,
            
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

        var proposal = await scenario.Lifecycle.ProposePaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, scenario.ContractBasisEventId,
            scenario.LinkProposalEventId, "MILESTONE-CERT-001", "Accepted goods delivery",
            70m, "USD", new DateOnly(2027, 1, 15), milestonePreparer, "milestone-cert-propose");
        await scenario.Lifecycle.ReviewPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, true,
            "Delivery evidence and AP claim reconciled", "AUTH-MILESTONE-CERT-REVIEW",
            milestoneReviewer, "milestone-cert-review");

        var certified = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-001", certifier, "milestone-certify-001");
        var replay = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, invoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-001", certifier, "milestone-certify-001");

        Assert.Equal("ProcurementPaymentMilestoneCertified", certified.EventType);
        Assert.Equal(certified.Id, replay.Id);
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
        var secondCertification = await scenario.Lifecycle.CertifyPaymentMilestoneAsync(
            scenario.CompanyId, scenario.TenderNoticeId, proposal.Id, secondInvoice.Id,
            "PAYMENT-CERTIFICATE-EVIDENCE-002", certifier, "milestone-certify-002");
        Assert.Equal("ProcurementPaymentMilestoneCertified", secondCertification.EventType);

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
        decimal realisedAmount = 0m, bool reviewContractPoLink = true, bool createAmendment = true, decimal receiptQuantity = 5m)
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
                BaseCurrency = "USD", FunctionalCurrency = "USD"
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
        context.GlAccounts.AddRange(assetAccount, cogsAccount);
        var item = new InventoryItem
        {
            Id = inventoryItemId, CompanyId = companyId, Sku = "CO-ITEM-01",
            Name = "Change Order Item", UnitOfMeasure = "EA",
            AssetAccountId = assetAccount.Id, CogsAccountId = cogsAccount.Id, IsActive = true
        };
        var vendor = new Vendor
        {
            Id = vendorId, CompanyId = companyId, Code = "CO-VENDOR",
            Name = "Change Order Vendor", Currency = "USD", IsApproved = true,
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
            Total = 100m, Currency = "USD", FundCentreId = fundCentreId,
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
            "CONTRACT-CO-001", 1, originalContractDigest, 100m, "USD",
            new DateOnly(2026, 12, 2), new DateOnly(2027, 12, 31), 10m,
            contractPreparer, "contract-draft-co-001");
        await lifecycle.VerifyPerformanceSecurityAsync(companyId, tenderId, draft.Id,
            "Bank Guarantee", "BG-CO-001", "Test Bank", 10m, "USD",
            new DateOnly(2027, 12, 31), "SECURITY-EVIDENCE-CO-001",
            securityVerifier, "security-verify-co-001");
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
            var receipt = new GoodsReceipt
            {
                CompanyId = companyId, GrnNo = "GRN-CO-001", PurchaseOrderId = poId,
                ReceiptDate = new DateTime(2026, 12, 10)
            };
            receipt.Lines.Add(new GoodsReceiptLine
            {
                PurchaseOrderLineId = poLineId, InventoryItemId = inventoryItemId,
                QuantityReceived = receiptQuantity, UnitCost = 10m,
                CreatedBy = Guid.NewGuid()
            });
            context.GoodsReceipts.Add(receipt);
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
