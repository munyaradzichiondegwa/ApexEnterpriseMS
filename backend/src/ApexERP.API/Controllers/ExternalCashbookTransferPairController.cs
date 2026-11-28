using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Application.Security;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

public sealed record ProposeExternalCashbookTransferPairRequest(
    Guid FromTransactionId,
    Guid ToTransactionId,
    string TransferReference,
    decimal Amount,
    string Currency,
    string EvidenceReference,
    Guid ApproverId);

public sealed record DecideExternalCashbookTransferPairRequest(bool Approved, string? Comments);

/// <summary>
/// Controls inter-account transfer pairing for IPSAS 24. Pair approval removes the two
/// internal movements from budget revenue/expense actuals; it never deletes or nets the
/// underlying cashbook movements or changes either authenticated source row.
/// </summary>
[Route("api/v1/ipsas24/external-cashbooks/transfer-pairs")]
public sealed class ExternalCashbookTransferPairController : ApiControllerBase
{
    private const string RequestType = "ExternalCashbookTransferPair";
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ExternalCashbookTransferPairController(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpPost]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> Propose(ProposeExternalCashbookTransferPairRequest req, CancellationToken ct)
    {
        if (req.FromTransactionId == Guid.Empty || req.ToTransactionId == Guid.Empty ||
            req.FromTransactionId == req.ToTransactionId || req.ApproverId == Guid.Empty ||
            req.Amount <= 0m || string.IsNullOrWhiteSpace(req.TransferReference) ||
            req.TransferReference.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(req.EvidenceReference) || req.EvidenceReference.Trim().Length > 1000 ||
            string.IsNullOrWhiteSpace(req.Currency) || req.Currency.Trim().Length != 3)
            return BadRequest(new { error = "Two distinct source rows, a positive amount, three-character currency, exact transfer reference, supporting evidence and a separate approver are required." });

        try
        {
            var pair = await _db.InTransactionAsync(async token =>
            {
                var first = req.FromTransactionId.CompareTo(req.ToTransactionId) < 0
                    ? req.FromTransactionId : req.ToTransactionId;
                var second = first == req.FromTransactionId ? req.ToTransactionId : req.FromTransactionId;
                await _db.AcquireTransactionLockAsync($"ipsas24-cashbook-transfer-row:{CompanyId:N}:{first:N}", token);
                await _db.AcquireTransactionLockAsync($"ipsas24-cashbook-transfer-row:{CompanyId:N}:{second:N}", token);

                var outgoing = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                    x.Id == req.FromTransactionId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The outgoing source row was not found in this company.");
                var incoming = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                    x.Id == req.ToTransactionId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The incoming source row was not found in this company.");
                var firstBatchId = outgoing.ImportBatchId.CompareTo(incoming.ImportBatchId) < 0
                    ? outgoing.ImportBatchId : incoming.ImportBatchId;
                var secondBatchId = firstBatchId == outgoing.ImportBatchId
                    ? incoming.ImportBatchId : outgoing.ImportBatchId;
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{firstBatchId:N}", token);
                if (secondBatchId != firstBatchId)
                    await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{secondBatchId:N}", token);
                await _db.Entry(outgoing).ReloadAsync(token);
                await _db.Entry(incoming).ReloadAsync(token);
                var outgoingBatch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                    x.Id == outgoing.ImportBatchId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The outgoing source batch is missing.");
                var incomingBatch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                    x.Id == incoming.ImportBatchId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The incoming source batch is missing.");

                ValidateEvidence(outgoing, incoming, outgoingBatch, incomingBatch,
                    req.TransferReference.Trim(), req.Amount, req.Currency.Trim().ToUpperInvariant(), UserId);
                if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                    x.CompanyId == CompanyId &&
                    x.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    (x.SourceRecordId == outgoing.Id || x.SourceRecordId == incoming.Id) &&
                    x.Status != PublicSectorBudgetActualStatus.Rejected &&
                    x.Status != PublicSectorBudgetActualStatus.Reversed))
                    throw new InvalidOperationException("A source row already used by a budget actual cannot be paired. Reverse and certify the existing actual first.");
                if (await _db.PublicSectorCashSourceReconciliationLines.AnyAsync(x =>
                    x.CompanyId == CompanyId && (x.SourceRecordId == outgoing.Id || x.SourceRecordId == incoming.Id)))
                    throw new InvalidOperationException("A source row already included in record-level cash reconciliation cannot be paired. Resolve the existing reconciliation revision first.");
                var approver = await _db.Users.FirstOrDefaultAsync(x =>
                    x.Id == req.ApproverId && x.CompanyId == CompanyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("The proposed approver is not an active user in this company.");
                if (approver.Id == UserId || IsSourceActor(approver.Id, outgoingBatch, incomingBatch))
                    throw new InvalidOperationException("The approver must be independent of the proposer, both source uploaders and both source authenticators.");

                if (await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.Status != ExternalCashbookTransferPairStatus.Rejected &&
                    (x.FromTransactionId == outgoing.Id || x.ToTransactionId == outgoing.Id ||
                     x.FromTransactionId == incoming.Id || x.ToTransactionId == incoming.Id), token))
                    throw new InvalidOperationException("One or both source rows are already reserved by a pending or approved transfer pair.");

                var pairId = Guid.NewGuid();
                var workflow = new WorkflowRequest
                {
                    CompanyId = CompanyId,
                    RequestType = RequestType,
                    ReferenceId = pairId,
                    ReferenceTable = nameof(ExternalCashbookTransferPair),
                    SubmittedBy = UserId,
                    CurrentApproverId = approver.Id,
                    Amount = req.Amount,
                    Status = WorkflowStatus.Pending,
                    Notes = req.EvidenceReference.Trim()
                };
                _db.WorkflowRequests.Add(workflow);

                var item = new ExternalCashbookTransferPair
                {
                    Id = pairId,
                    CompanyId = CompanyId,
                    FromTransactionId = outgoing.Id,
                    ToTransactionId = incoming.Id,
                    TransferReference = req.TransferReference.Trim(),
                    Amount = req.Amount,
                    Currency = req.Currency.Trim().ToUpperInvariant(),
                    EvidenceReference = req.EvidenceReference.Trim(),
                    ProposedBy = UserId,
                    ProposedAt = DateTime.UtcNow,
                    WorkflowRequestId = workflow.Id,
                    Status = ExternalCashbookTransferPairStatus.PendingApproval,
                    CreatedBy = UserId
                };
                _db.ExternalCashbookTransferPairs.Add(item);
                _audit.Record(CompanyId, UserId, "ExternalCashbookTransferPair.Proposed", "PublicSector",
                    nameof(ExternalCashbookTransferPair), item.Id, null,
                    new { item.FromTransactionId, item.ToTransactionId, item.TransferReference,
                        item.Amount, item.Currency, item.EvidenceReference, ApproverId = approver.Id,
                        item.WorkflowRequestId });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(pair);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "A source row was concurrently reserved or the transfer-pair evidence failed a database constraint. Reload the source rows and retry." }); }
    }

    [HttpPost("{id:guid}/decide")]
    [HasPermission(Permissions.WorkflowDecide)]
    public async Task<IActionResult> Decide(Guid id, DecideExternalCashbookTransferPairRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Comments) || req.Comments.Trim().Length < 5 || req.Comments.Length > 2000)
            return BadRequest(new { error = "A decision comment of 5 to 2,000 characters is required for the audit record." });
        try
        {
            var result = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"ipsas24-cashbook-transfer-pair:{CompanyId:N}:{id:N}", token);
                var pair = await _db.ExternalCashbookTransferPairs.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Transfer pair not found.");
                if (pair.Status != ExternalCashbookTransferPairStatus.PendingApproval)
                    throw new InvalidOperationException("This transfer pair has already received a terminal decision.");

                var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x =>
                    x.Id == pair.WorkflowRequestId && x.CompanyId == CompanyId &&
                    x.ReferenceId == pair.Id && x.RequestType == RequestType, token)
                    ?? throw new InvalidOperationException("The linked approval workflow is missing or inconsistent.");
                if (workflow.Status != WorkflowStatus.Pending || workflow.CurrentApproverId != UserId ||
                    workflow.SubmittedBy != pair.ProposedBy || workflow.SubmittedBy == UserId)
                    throw new InvalidOperationException("Only the independently assigned approver may decide this pending transfer pair.");

                var outgoing = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                    x.Id == pair.FromTransactionId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The outgoing source row is no longer available.");
                var incoming = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                    x.Id == pair.ToTransactionId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The incoming source row is no longer available.");
                var firstBatchId = outgoing.ImportBatchId.CompareTo(incoming.ImportBatchId) < 0
                    ? outgoing.ImportBatchId : incoming.ImportBatchId;
                var secondBatchId = firstBatchId == outgoing.ImportBatchId
                    ? incoming.ImportBatchId : outgoing.ImportBatchId;
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{firstBatchId:N}", token);
                if (secondBatchId != firstBatchId)
                    await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{secondBatchId:N}", token);
                await _db.Entry(outgoing).ReloadAsync(token);
                await _db.Entry(incoming).ReloadAsync(token);
                var outgoingBatch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                    x.Id == outgoing.ImportBatchId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The outgoing source batch is no longer available.");
                var incomingBatch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                    x.Id == incoming.ImportBatchId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("The incoming source batch is no longer available.");
                if (req.Approved)
                {
                    ValidateEvidence(outgoing, incoming, outgoingBatch, incomingBatch,
                        pair.TransferReference, pair.Amount, pair.Currency, pair.ProposedBy);
                }
                else if (outgoingBatch.Status != ExternalCashbookImportStatus.Authenticated ||
                         incomingBatch.Status != ExternalCashbookImportStatus.Authenticated)
                {
                    throw new InvalidOperationException("The source batches must remain authenticated before the proposal can be rejected.");
                }
                if (IsSourceActor(UserId, outgoingBatch, incomingBatch) ||
                    UserId == pair.ProposedBy || UserId == outgoing.MatchedBy || UserId == incoming.MatchedBy ||
                    UserId == outgoing.ExcludedBy || UserId == incoming.ExcludedBy)
                    throw new InvalidOperationException("A proposer, source uploader, authenticator, matcher or excluder cannot decide this transfer pair.");
                if (!await _db.Users.AnyAsync(x => x.Id == UserId && x.CompanyId == CompanyId && x.IsActive, token))
                    throw new InvalidOperationException("The assigned approver must remain an active user in this company.");

                _db.WorkflowApprovals.Add(new WorkflowApproval
                {
                    CompanyId = CompanyId,
                    WorkflowRequestId = workflow.Id,
                    Tier = 0,
                    ApproverId = UserId,
                    Approved = req.Approved,
                    Comments = req.Comments,
                    DecidedAt = DateTime.UtcNow
                });
                // Persist the decision evidence before the database trigger validates the
                // workflow status transition and the terminal pair decision.
                await _db.SaveChangesAsync(token);
                workflow.Status = req.Approved ? WorkflowStatus.Approved : WorkflowStatus.Rejected;
                await _db.SaveChangesAsync(token);
                if (req.Approved)
                {
                    pair.Status = ExternalCashbookTransferPairStatus.Approved;
                    pair.ApprovedBy = UserId;
                    pair.ApprovedAt = DateTime.UtcNow;
                }
                else
                {
                    pair.Status = ExternalCashbookTransferPairStatus.Rejected;
                    pair.RejectedBy = UserId;
                    pair.RejectedAt = DateTime.UtcNow;
                }
                _audit.Record(CompanyId, UserId,
                    req.Approved ? "ExternalCashbookTransferPair.Approved" : "ExternalCashbookTransferPair.Rejected",
                    "PublicSector", nameof(ExternalCashbookTransferPair), pair.Id,
                    new { Status = ExternalCashbookTransferPairStatus.PendingApproval },
                    new { pair.Status, DecisionBy = UserId, DecisionAt = DateTime.UtcNow, Comments = req.Comments });
                await _db.SaveChangesAsync(token);
                return pair;
            }, ct);
            return Ok(new { result.Id, result.Status, result.FromTransactionId, result.ToTransactionId,
                result.TransferReference, result.Amount, result.Currency, result.ApprovedBy, result.ApprovedAt,
                result.RejectedBy, result.RejectedAt,
                ExcludedFromBudgetRevenueAndExpense = result.Status == ExternalCashbookTransferPairStatus.Approved,
                CashMovementsPreserved = true });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "The transfer-pair decision conflicted with a concurrent source or workflow change. Reload and review the current state." }); }
    }

    [HttpGet]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var pairs = await _db.ExternalCashbookTransferPairs.AsNoTracking()
            .Where(x => x.CompanyId == CompanyId)
            .OrderByDescending(x => x.ProposedAt)
            .Select(x => new { x.Id, x.FromTransactionId, x.ToTransactionId, x.TransferReference,
                x.Amount, x.Currency, x.EvidenceReference, x.ProposedBy, x.ProposedAt,
                x.WorkflowRequestId, x.Status, x.ApprovedBy, x.ApprovedAt, x.RejectedBy, x.RejectedAt })
            .ToListAsync(ct);
        return Ok(pairs);
    }

    private static bool IsSourceActor(Guid actorId,
        ExternalCashbookImportBatch outgoing, ExternalCashbookImportBatch incoming) =>
        actorId == outgoing.UploadedBy || actorId == incoming.UploadedBy ||
        actorId == outgoing.IndependentlyReviewedBy || actorId == incoming.IndependentlyReviewedBy;

    private static void ValidateEvidence(
        ExternalCashbookImportedTransaction outgoing,
        ExternalCashbookImportedTransaction incoming,
        ExternalCashbookImportBatch outgoingBatch,
        ExternalCashbookImportBatch incomingBatch,
        string transferReference, decimal amount, string currency, Guid proposerId)
    {
        if (outgoingBatch.Status != ExternalCashbookImportStatus.Authenticated ||
            incomingBatch.Status != ExternalCashbookImportStatus.Authenticated ||
            string.IsNullOrWhiteSpace(outgoingBatch.IndependentEvidenceReference) ||
            string.IsNullOrWhiteSpace(incomingBatch.IndependentEvidenceReference) ||
            !outgoingBatch.ReviewWorkflowId.HasValue || !incomingBatch.ReviewWorkflowId.HasValue ||
            !outgoingBatch.IndependentlyReviewedBy.HasValue || !incomingBatch.IndependentlyReviewedBy.HasValue ||
            outgoingBatch.IndependentlyReviewedBy == outgoingBatch.UploadedBy ||
            incomingBatch.IndependentlyReviewedBy == incomingBatch.UploadedBy)
            throw new InvalidOperationException("Both transfer legs must belong to independently authenticated cashbook batches with complete, segregated source evidence.");
        if (outgoing.Status != ExternalCashbookTransactionStatus.Imported ||
            incoming.Status != ExternalCashbookTransactionStatus.Imported ||
            outgoing.IsReversal || incoming.IsReversal)
            throw new InvalidOperationException("Both transfer legs must be unmatched, non-reversal source rows.");
        if (outgoing.Debit < 0m || outgoing.Credit < 0m || incoming.Debit < 0m || incoming.Credit < 0m ||
            outgoing.Debit + outgoing.Credit != amount || incoming.Debit + incoming.Credit != amount ||
            amount <= 0m || !string.Equals(outgoing.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(incoming.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(outgoingBatch.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(incomingBatch.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(outgoing.ExternalAccountCode, outgoingBatch.SourceAccountCode, StringComparison.Ordinal) ||
            !string.Equals(incoming.ExternalAccountCode, incomingBatch.SourceAccountCode, StringComparison.Ordinal) ||
            outgoing.TransactionDate < outgoingBatch.PeriodStart || outgoing.TransactionDate >= outgoingBatch.PeriodEnd ||
            incoming.TransactionDate < incomingBatch.PeriodStart || incoming.TransactionDate >= incomingBatch.PeriodEnd)
            throw new InvalidOperationException("Both source rows and batches must agree exactly on amount, currency, registered account identity and authenticated period.");
        if (!string.Equals(outgoing.SourceDocumentReference, transferReference, StringComparison.Ordinal) ||
            !string.Equals(incoming.SourceDocumentReference, transferReference, StringComparison.Ordinal))
            throw new InvalidOperationException("The exact transfer reference must be present on both authenticated source rows.");
        var outgoingIsOutflow = outgoingBatch.CreditsIncreaseBalance
            ? outgoing.Debit == amount && outgoing.Credit == 0m
            : outgoing.Credit == amount && outgoing.Debit == 0m;
        var incomingIsInflow = incomingBatch.CreditsIncreaseBalance
            ? incoming.Credit == amount && incoming.Debit == 0m
            : incoming.Debit == amount && incoming.Credit == 0m;
        if (!outgoingIsOutflow || !incomingIsInflow)
            throw new InvalidOperationException("The source rows must be opposite cash-flow legs: an outflow from one account and an inflow to the other.");
        if (outgoingBatch.SourceSystemCode == incomingBatch.SourceSystemCode &&
            outgoingBatch.SourceLedgerIdentifier == incomingBatch.SourceLedgerIdentifier &&
            outgoingBatch.SourceAccountCode == incomingBatch.SourceAccountCode)
            throw new InvalidOperationException("A transfer pair must link two distinct source cash accounts.");
        if (IsSourceActor(proposerId, outgoingBatch, incomingBatch))
            throw new InvalidOperationException("The proposer cannot be either source uploader or source authenticator.");
    }
}
