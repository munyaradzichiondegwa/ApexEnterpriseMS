using System.Security.Cryptography;
using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Application.Security;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

public sealed record UploadExternalCashbookRequest(
    string SourceSystemCode,
    string SourceSystemName,
    string SourceAccountCode,
    string StatementReference,
    string Currency,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalDebits,
    decimal TotalCredits,
    int TransactionCount,
    bool? CreditsIncreaseBalance,
    IFormFile File,
    Guid? ExpectedCashSourceId = null,
    string SourceLedgerIdentifier = "");

public sealed record ReviewExternalCashbookRequest(string EvidenceReference);
public sealed record MatchExternalCashbookBankTransactionRequest(Guid BankTransactionId);
public sealed record MatchExternalCashbookSourceRequest(Guid SourceRecordId);
public sealed record ExcludeExternalCashbookTransactionRequest(string Reason, string EvidenceReference);

/// <summary>
/// Imports a separately maintained cashbook or subledger as evidence only. Authenticated
/// source rows are not automatically IPSAS 24 actuals and are not added to the bank/AR/AP
/// source population. A later reconciliation and allocation workflow must explicitly do that.
/// </summary>
[Route("api/v1/ipsas24/external-cashbooks")]
public sealed class ExternalCashbookImportController : ApiControllerBase
{
    private const long MaxUploadBytes = 20 * 1024 * 1024;
    private readonly ApexErpDbContext _db;
    private readonly ApprovalChainService _approvals;
    private readonly AuditService _audit;

    public ExternalCashbookImportController(ApexErpDbContext db, ApprovalChainService approvals, AuditService audit)
    {
        _db = db;
        _approvals = approvals;
        _audit = audit;
    }

    [HttpPost("imports")]
    [Consumes("multipart/form-data")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> Upload([FromForm] UploadExternalCashbookRequest req, CancellationToken ct)
    {
        if (req.File == null || req.File.Length <= 0 || req.File.Length > MaxUploadBytes)
            return BadRequest(new { error = "Upload a non-empty cashbook CSV no larger than 20 MB." });
        if (req.PeriodStart.Kind != DateTimeKind.Utc || req.PeriodEnd.Kind != DateTimeKind.Utc ||
            req.PeriodStart >= req.PeriodEnd)
            return BadRequest(new { error = "Cashbook period boundaries must be valid UTC timestamps." });
        if (!req.CreditsIncreaseBalance.HasValue)
            return BadRequest(new { error = "The source's debit/credit balance convention must be explicitly selected." });
        if (!req.ExpectedCashSourceId.HasValue || req.ExpectedCashSourceId.Value == Guid.Empty)
            return BadRequest(new { error = "An approved expected-cash-source registration is required before an external cashbook can be imported." });
        if (string.IsNullOrWhiteSpace(req.SourceSystemCode) || req.SourceSystemCode.Trim().Length > 80 ||
            string.IsNullOrWhiteSpace(req.SourceSystemName) || req.SourceSystemName.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(req.SourceLedgerIdentifier) || req.SourceLedgerIdentifier.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(req.SourceAccountCode) || req.SourceAccountCode.Trim().Length > 100 ||
            string.IsNullOrWhiteSpace(req.StatementReference) || req.StatementReference.Trim().Length > 160)
            return BadRequest(new { error = "Source system code/name, account code and statement reference are required and must fit their documented limits." });
        var sourceLedgerIdentifier = req.SourceLedgerIdentifier?.Trim();
        if (string.IsNullOrWhiteSpace(sourceLedgerIdentifier))
            return BadRequest(new { error = "A source ledger identifier is required." });

        try
        {
            await using var stream = new MemoryStream((int)req.File.Length);
            await req.File.CopyToAsync(stream, ct);
            var bytes = stream.ToArray();
            var currency = req.Currency?.Trim().ToUpperInvariant() ?? string.Empty;
            var parsed = ExternalCashbookCsvParser.Parse(bytes, currency, req.PeriodStart, req.PeriodEnd,
                req.TotalDebits, req.TotalCredits, req.OpeningBalance, req.ClosingBalance, req.TransactionCount, req.CreditsIncreaseBalance.Value);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var mediaType = string.IsNullOrWhiteSpace(req.File.ContentType) ? "text/csv" : req.File.ContentType.Trim();
            var fileName = Path.GetFileName(req.File.FileName.Replace((char)92, '/'));
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "external-cashbook.csv";
            if (fileName.Length > 255 || mediaType.Length > 128)
                return BadRequest(new { error = "File name or media type exceeds the supported metadata length." });

            var batch = await _db.InTransactionAsync(async token =>
            {
                // Imported external cashbook rows are currency-bearing source evidence and
                // participate in the same company configuration guard as bank statements.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                var sourceCode = req.SourceSystemCode.Trim().ToUpperInvariant();
                var accountCode = req.SourceAccountCode.Trim();
                await _db.AcquireTransactionLockAsync(
                    $"ipsas24-external-cashbook:{CompanyId:N}:{sourceCode}:{accountCode}", token);

                var registration = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                    x.Id == req.ExpectedCashSourceId.Value && x.CompanyId == CompanyId &&
                    x.BudgetVersionId != Guid.Empty && x.SourceKind == "ExternalCashbook" &&
                    x.Status == "Approved", token)
                    ?? throw new InvalidOperationException("The selected external cashbook source is not an approved registration for this company.");
                if (registration.SourceOwnerAuthorityReviewStatus != "DocumentaryEvidenceReviewed" ||
                    !registration.SourceOwnerAuthorityReviewedBy.HasValue ||
                    !registration.SourceOwnerAuthorityReviewedAt.HasValue)
                    throw new InvalidOperationException("The source-owner authority evidence has not completed independent documentary review.");
                if (!string.Equals(registration.ExternalSourceSystemCode, sourceCode, StringComparison.Ordinal) ||
                    !string.Equals(registration.ExternalAccountCode, accountCode, StringComparison.Ordinal) ||
                    !string.Equals(registration.ExternalLedgerIdentifier, sourceLedgerIdentifier, StringComparison.Ordinal))
                    throw new InvalidOperationException("The import source-system, ledger or account identity does not match the approved expected-source registration.");
                if (!string.Equals(registration.ExternalCurrency, currency, StringComparison.Ordinal) ||
                    registration.ExternalCreditsIncreaseBalance != req.CreditsIncreaseBalance ||
                    req.PeriodStart < registration.EffectiveFrom || req.PeriodEnd > registration.EffectiveTo)
                    throw new InvalidOperationException("The import currency, debit/credit convention or period falls outside the approved expected-source registration.");

                if (await _db.ExternalCashbookImportBatches.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.SourceSystemCode == sourceCode &&
                    x.SourceAccountCode == accountCode && x.StatementReference == req.StatementReference.Trim(), token))
                    throw new InvalidOperationException("This source statement reference has already been imported.");

                if (await _db.ExternalCashbookImportBatches.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.SourceSystemCode == sourceCode &&
                    x.SourceAccountCode == accountCode &&
                    x.Status != ExternalCashbookImportStatus.Rejected &&
                    x.PeriodStart < req.PeriodEnd && x.PeriodEnd > req.PeriodStart, token))
                    throw new InvalidOperationException("Cashbook periods for this source account cannot overlap. Resolve or formally replace the existing batch first.");

                var externalIds = parsed.Transactions.Select(x => x.ExternalTransactionId).ToArray();
                var fingerprints = parsed.Transactions.Select(x => x.TransactionFingerprint).ToArray();
                var previousBatchEnvelopes = await _db.ExternalCashbookImportBatches
                    .Where(x => x.CompanyId == CompanyId && x.SourceSystemCode == sourceCode &&
                        x.SourceAccountCode == accountCode && x.Status != ExternalCashbookImportStatus.Rejected)
                    .OrderByDescending(x => x.PeriodEnd)
                    .ToListAsync(token);

                // Once a source account has an accepted import, subsequent periods must be
                // contiguous and carry forward the exact closing balance. This prevents a
                // technically valid CSV from silently leaving an unreported gap or resetting
                // the opening balance between imports. The first period still needs its opening
                // balance corroborated by the independently reviewed source-owner evidence.
                if (previousBatchEnvelopes.Count > 0)
                {
                    var latest = previousBatchEnvelopes[0];
                    if (req.PeriodStart < latest.PeriodEnd)
                        throw new InvalidOperationException("Cashbook periods must be imported in chronological order; an earlier period cannot be added after a later period has been accepted.");
                    if (req.PeriodStart != latest.PeriodEnd)
                        throw new InvalidOperationException($"Cashbook period continuity gap: the next period must start exactly at {latest.PeriodEnd:O}.");
                    if (req.OpeningBalance != latest.ClosingBalance)
                        throw new InvalidOperationException("The next cashbook opening balance must exactly equal the preceding accepted period's closing balance.");
                    if (!string.Equals(currency, latest.Currency, StringComparison.OrdinalIgnoreCase) ||
                        req.CreditsIncreaseBalance.Value != latest.CreditsIncreaseBalance)
                        throw new InvalidOperationException("Currency and debit/credit balance convention cannot change between consecutive cashbook periods without a separately approved source-registration revision.");
                }

                var previousBatches = previousBatchEnvelopes.Select(x => x.Id).ToArray();
                if (previousBatches.Length > 0 && await _db.ExternalCashbookImportedTransactions.AnyAsync(x =>
                    x.CompanyId == CompanyId && previousBatches.Contains(x.ImportBatchId) &&
                    (externalIds.Contains(x.ExternalTransactionId) || fingerprints.Contains(x.TransactionFingerprint)), token))
                    throw new InvalidOperationException("The source account has already supplied one or more transaction identifiers or fingerprints.");
                var reversalRows = parsed.Transactions.Where(x => x.IsReversal).ToArray();
                if (reversalRows.Length > 0)
                {
                    // A single original transaction may have at most one full reversal across
                    // the complete source-account history, including this incoming batch.
                    if (reversalRows.GroupBy(x => x.OriginalTransactionId, StringComparer.Ordinal)
                        .Any(group => group.Count() > 1))
                        throw new InvalidOperationException("A source transaction cannot be reversed more than once in the same cashbook import.");

                    var originalIds = reversalRows.Select(x => x.OriginalTransactionId!).Distinct().ToArray();
                    var priorOriginals = previousBatches.Length == 0
                        ? new List<ExternalCashbookImportedTransaction>()
                        : await _db.ExternalCashbookImportedTransactions.Where(x =>
                            x.CompanyId == CompanyId && previousBatches.Contains(x.ImportBatchId) &&
                            originalIds.Contains(x.ExternalTransactionId)).ToListAsync(token);
                    var priorReversals = previousBatches.Length == 0
                        ? new List<ExternalCashbookImportedTransaction>()
                        : await _db.ExternalCashbookImportedTransactions.Where(x =>
                            x.CompanyId == CompanyId && previousBatches.Contains(x.ImportBatchId) &&
                            x.IsReversal && originalIds.Contains(x.OriginalTransactionId!)).ToListAsync(token);
                    var currentById = parsed.Transactions.ToDictionary(x => x.ExternalTransactionId, StringComparer.Ordinal);
                    foreach (var reversal in reversalRows)
                    {
                        var originalId = reversal.OriginalTransactionId!;
                        if (priorReversals.Any(x => x.OriginalTransactionId == originalId))
                            throw new InvalidOperationException($"Reversal {reversal.ExternalTransactionId} attempts to reverse a transaction that was already reversed.");
                        ParsedExternalCashbookRow? currentOriginal = currentById.TryGetValue(originalId, out var found)
                            ? found : null;
                        var priorOriginal = priorOriginals.SingleOrDefault(x => x.ExternalTransactionId == originalId);
                        var originalIsReversal = currentOriginal?.IsReversal ?? priorOriginal?.IsReversal ?? false;
                        var originalDebit = currentOriginal?.Debit ?? priorOriginal?.Debit;
                        var originalCredit = currentOriginal?.Credit ?? priorOriginal?.Credit;
                        if (originalDebit == null || originalCredit == null || originalIsReversal ||
                            reversal.Debit != originalCredit.Value || reversal.Credit != originalDebit.Value)
                            throw new InvalidOperationException($"Reversal {reversal.ExternalTransactionId} must reference an existing, unreversed source transaction and fully reverse its debit/credit amounts. Partial reversals are not supported by this import version.");
                    }
                }

                var item = new ExternalCashbookImportBatch
                {
                    CompanyId = CompanyId,
                    ExpectedCashSourceId = registration.Id,
                    SourceLedgerIdentifier = sourceLedgerIdentifier,
                    SourceSystemCode = sourceCode,
                    SourceSystemName = req.SourceSystemName?.Trim() ?? throw new InvalidOperationException("An external cashbook source-system name is required."),
                    SourceAccountCode = accountCode,
                    StatementReference = req.StatementReference.Trim(),
                    Currency = currency,
                    CreditsIncreaseBalance = req.CreditsIncreaseBalance.Value,
                    PeriodStart = req.PeriodStart,
                    PeriodEnd = req.PeriodEnd,
                    OpeningBalance = req.OpeningBalance,
                    ClosingBalance = req.ClosingBalance,
                    TotalDebits = parsed.TotalDebits,
                    TotalCredits = parsed.TotalCredits,
                    TransactionCount = parsed.Transactions.Count,
                    OriginalFileName = fileName,
                    MediaType = mediaType,
                    ParserVersion = ExternalCashbookCsvParser.ParserVersion,
                    Sha256 = sha,
                    ByteLength = bytes.LongLength,
                    OriginalBytes = bytes,
                    UploadedBy = UserId,
                    UploadedAt = DateTime.UtcNow,
                    Status = ExternalCashbookImportStatus.PendingIndependentReview,
                    CreatedBy = UserId
                };
                _db.ExternalCashbookImportBatches.Add(item);
                foreach (var row in parsed.Transactions)
                    _db.ExternalCashbookImportedTransactions.Add(new ExternalCashbookImportedTransaction
                    {
                        CompanyId = CompanyId,
                        ImportBatchId = item.Id,
                        ExternalTransactionId = row.ExternalTransactionId,
                        TransactionDate = row.TransactionDate,
                        PostingDate = row.PostingDate,
                        SourceDocumentReference = row.SourceDocumentReference,
                        Description = row.Description,
                        Debit = row.Debit,
                        Credit = row.Credit,
                        Currency = row.Currency,
                        ExternalAccountCode = row.ExternalAccountCode,
                        IsReversal = row.IsReversal,
                        OriginalTransactionId = row.OriginalTransactionId,
                        SourceLineNumber = row.SourceLineNumber,
                        TransactionFingerprint = row.TransactionFingerprint,
                        Status = ExternalCashbookTransactionStatus.Imported,
                        CreatedBy = UserId
                    });
                _audit.Record(CompanyId, UserId, "ExternalCashbookImportBatch.Uploaded", "PublicSector",
                    nameof(ExternalCashbookImportBatch), item.Id, null,
                    new { item.ExpectedCashSourceId, item.SourceLedgerIdentifier, item.SourceSystemCode, item.SourceSystemName,
                        item.SourceAccountCode, item.StatementReference,
                        item.PeriodStart, item.PeriodEnd, item.TransactionCount, item.TotalDebits,
                        item.TotalCredits, item.Sha256, item.ByteLength, item.ParserVersion,
                        Status = "PendingIndependentReview" });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);

            return Ok(new { batch.Id, batch.SourceSystemCode, batch.SourceAccountCode,
                batch.StatementReference, batch.Status, batch.TransactionCount, batch.TotalDebits,
                batch.TotalCredits, batch.Sha256, batch.ByteLength,
                RequiresIndependentReview = true, IncludedInBudgetActuals = false });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "A duplicate source statement or transaction was detected. No partial import was retained." }); }
    }

    [HttpPost("imports/{id:guid}/submit-review")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> SubmitReview(Guid id, CancellationToken ct)
    {
        try
        {
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                var batch = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token);
                if (batch is null) return NotFound();
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);

                // The batch was read before acquiring the advisory lock. A concurrent submitter
                // may have committed while this request waited, so refresh the tracked row before
                // validating the transition. Without this reload, two requests could each create
                // an approval workflow for the same import batch.
                await _db.Entry(batch).ReloadAsync(token);
                if (batch.Status != ExternalCashbookImportStatus.PendingIndependentReview ||
                    batch.UploadedBy != UserId || batch.ReviewWorkflowId.HasValue)
                    throw new InvalidOperationException("Only the uploader may submit an unsubmitted batch for independent source review.");
                var workflow = await _approvals.SubmitForApprovalAsync(CompanyId,
                    "ExternalCashbookImportBatch", batch.Id, nameof(ExternalCashbookImportBatch),
                    UserId, batch.TotalDebits + batch.TotalCredits, null,
                    batch.StatementReference, token);
                batch.ReviewWorkflowId = workflow.Id;
                _audit.Record(CompanyId, UserId, "ExternalCashbookImportBatch.SubmittedForIndependentReview",
                    "PublicSector", nameof(ExternalCashbookImportBatch), batch.Id,
                    new { batch.Status, ReviewWorkflowId = (Guid?)null },
                    new { batch.Status, batch.ReviewWorkflowId, WorkflowStatus = workflow.Status });
                await _db.SaveChangesAsync(token);
                return Ok(new { batch.Id, batch.Status, batch.ReviewWorkflowId });
            }, ct);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/authenticate")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> Authenticate(Guid id, ReviewExternalCashbookRequest req, CancellationToken ct)
    {
        try
        {
            var batch = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);
                var item = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("External cashbook import batch not found.");
                if (item.Status != ExternalCashbookImportStatus.PendingIndependentReview ||
                    !item.ReviewWorkflowId.HasValue || item.UploadedBy == UserId)
                    throw new InvalidOperationException("An independent reviewer must authenticate a submitted cashbook batch.");
                if (string.IsNullOrWhiteSpace(req.EvidenceReference) || req.EvidenceReference.Trim().Length > 1000)
                    throw new InvalidOperationException("An independent source-owner confirmation/evidence reference is required.");
                var workflow = await _db.WorkflowRequests.Include(x => x.Approvals).SingleOrDefaultAsync(x =>
                    x.Id == item.ReviewWorkflowId.Value && x.CompanyId == CompanyId &&
                    x.RequestType == "ExternalCashbookImportBatch" && x.ReferenceId == item.Id &&
                    x.Status == WorkflowStatus.Approved &&
                    x.Approvals.Any(a => a.Approved && a.ApproverId == UserId), token)
                    ?? throw new InvalidOperationException("An approved independent source-review workflow is required.");
                if (workflow.SubmittedBy == UserId || item.UploadedBy == UserId)
                    throw new InvalidOperationException("The uploader or workflow submitter cannot authenticate the source batch.");
                var storedHash = Convert.ToHexString(SHA256.HashData(item.OriginalBytes)).ToLowerInvariant();
                if (item.ByteLength != item.OriginalBytes.LongLength ||
                    !string.Equals(storedHash, item.Sha256, StringComparison.Ordinal))
                    throw new InvalidOperationException("The retained original cashbook file failed its byte-length or SHA-256 integrity check.");
                var reparsed = ExternalCashbookCsvParser.Parse(item.OriginalBytes, item.Currency,
                    item.PeriodStart, item.PeriodEnd, item.TotalDebits, item.TotalCredits,
                    item.OpeningBalance, item.ClosingBalance, item.TransactionCount,
                    item.CreditsIncreaseBalance);
                var storedRows = await _db.ExternalCashbookImportedTransactions.Where(x =>
                    x.CompanyId == CompanyId && x.ImportBatchId == item.Id).ToListAsync(token);
                var parsedById = reparsed.Transactions.ToDictionary(x => x.ExternalTransactionId, StringComparer.Ordinal);
                if (storedRows.Count != item.TransactionCount ||
                    storedRows.Any(x => !parsedById.TryGetValue(x.ExternalTransactionId, out var parsedRow) ||
                        !string.Equals(parsedRow.TransactionFingerprint, x.TransactionFingerprint, StringComparison.Ordinal)))
                    throw new InvalidOperationException("Persisted cashbook rows no longer agree with the immutable original file.");

                item.IndependentEvidenceReference = req.EvidenceReference.Trim();
                item.IndependentlyReviewedBy = UserId;
                item.IndependentlyReviewedAt = DateTime.UtcNow;
                item.Status = ExternalCashbookImportStatus.Authenticated;
                _audit.Record(CompanyId, UserId, "ExternalCashbookImportBatch.Authenticated", "PublicSector",
                    nameof(ExternalCashbookImportBatch), item.Id,
                    new { Status = ExternalCashbookImportStatus.PendingIndependentReview },
                    new { item.Status, item.IndependentEvidenceReference, item.IndependentlyReviewedBy,
                        item.IndependentlyReviewedAt });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(new { batch.Id, batch.Status, batch.IndependentlyReviewedBy,
                batch.IndependentlyReviewedAt, IncludedInBudgetActuals = false,
                NextRequiredStep = "Reconcile to the bank, AR and AP source populations; then approve mappings and source-register completeness." });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/exclude")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> ExcludeTransaction(Guid id, Guid transactionId,
        ExcludeExternalCashbookTransactionRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length > 500 ||
            string.IsNullOrWhiteSpace(req.EvidenceReference) || req.EvidenceReference.Trim().Length > 1000)
            return BadRequest(new { error = "A reason-coded exclusion and supporting evidence reference are required." });

        try
        {
            var excluded = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await AcquireCashbookRowLocksAsync(transactionId, token);
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);
                var batch = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId &&
                    x.Status == ExternalCashbookImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An independently authenticated cashbook batch is required before excluding a row.");
                if (batch.UploadedBy == UserId || batch.IndependentlyReviewedBy == UserId)
                    throw new InvalidOperationException("The uploader and source authenticator cannot approve a cashbook-row exclusion.");

                var line = await _db.ExternalCashbookImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId && x.ImportBatchId == batch.Id &&
                    x.Status == ExternalCashbookTransactionStatus.Imported, token)
                    ?? throw new InvalidOperationException("Only an unmatched, non-excluded cashbook row can be excluded.");
                await EnsureTransactionNotCapturedAsBudgetActualAsync(line.Id, token);

                line.Status = ExternalCashbookTransactionStatus.Excluded;
                line.ExclusionReason = $"{req.Reason.Trim()} | Evidence: {req.EvidenceReference.Trim()}";
                line.ExcludedBy = UserId;
                line.ExcludedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "ExternalCashbookTransaction.Excluded", "PublicSector",
                    nameof(ExternalCashbookImportedTransaction), line.Id,
                    new { Status = ExternalCashbookTransactionStatus.Imported },
                    new { line.Status, line.ExclusionReason, line.ExcludedBy, line.ExcludedAt });
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);

            return Ok(new { excluded.Id, excluded.Status, excluded.ExclusionReason,
                excluded.ExcludedBy, excluded.ExcludedAt, IncludedInBudgetActuals = false,
                ExclusionIndependentlyRecorded = true });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "The cashbook row was concurrently matched or excluded. Refresh and review its current state." }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/match-bank-transaction")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> MatchBankTransaction(Guid id, Guid transactionId,
        MatchExternalCashbookBankTransactionRequest req, CancellationToken ct)
    {
        try
        {
            var matched = await _db.InTransactionAsync(async token =>
            {
                // Match and reversal must share the same company-configuration serialization point.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-actual-source:{CompanyId:N}:{PublicSectorBudgetActualSourceKind.BankTransaction}:{req.BankTransactionId:N}", token);
                await AcquireCashbookRowLocksAsync(transactionId, token);
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);
                await _db.AcquireTransactionLockAsync($"bank-transaction:{CompanyId:N}:{req.BankTransactionId:N}", token);
                var batch = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId &&
                    x.Status == ExternalCashbookImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An independently authenticated cashbook batch is required before bank matching.");
                if (batch.UploadedBy == UserId || batch.IndependentlyReviewedBy == UserId)
                    throw new InvalidOperationException("The uploader and independent source reviewer cannot perform bank matching.");
                var line = await _db.ExternalCashbookImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId && x.ImportBatchId == batch.Id &&
                    x.Status == ExternalCashbookTransactionStatus.Imported, token)
                    ?? throw new InvalidOperationException("An unmatched imported cashbook row was not found.");
                await EnsureTransactionNotCapturedAsBudgetActualAsync(line.Id, token);
                var bankTransaction = await _db.BankTransactions.SingleOrDefaultAsync(x =>
                    x.Id == req.BankTransactionId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank transaction not found in this company.");
                var bankAccount = await _db.BankAccounts.SingleOrDefaultAsync(x =>
                    x.Id == bankTransaction.BankAccountId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank account for the selected transaction was not found.");
                await EnsureSourceRecordNotCapturedAsBudgetActualAsync(
                    PublicSectorBudgetActualSourceKind.BankTransaction, bankTransaction.Id, token);
                if (bankTransaction.IsReconciled || bankTransaction.MatchedStatementLineHash.HasValue ||
                    await _db.BankStatementImportedTransactions.AnyAsync(x =>
                        x.CompanyId == CompanyId &&
                        x.MatchedBankTransactionId == bankTransaction.Id &&
                        x.Status == BankStatementImportedTransactionStatus.Matched, token))
                    throw new InvalidOperationException("The bank transaction is already reconciled to an imported bank statement and cannot be allocated to a second cashbook source.");
                var journal = bankTransaction.JournalEntryId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                        x.Id == bankTransaction.JournalEntryId.Value && x.CompanyId == CompanyId, token)
                    : null;
                if (journal == null || journal.Status != JournalStatus.Posted ||
                    journal.EntryDate.Date != bankTransaction.TransactionDate.Date)
                    throw new InvalidOperationException("Only a bank transaction linked to its posted source journal on the exact transaction date can be matched.");
                if (journal.ReversalOfId.HasValue)
                {
                    var original = await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                        x.Id == journal.ReversalOfId.Value && x.CompanyId == CompanyId, token);
                    if (original == null || original.Status != JournalStatus.Reversed ||
                        !JournalReversesExactly(original, journal) ||
                        await _db.JournalEntries.CountAsync(x =>
                            x.CompanyId == CompanyId && x.ReversalOfId == original.Id, token) != 1)
                        throw new InvalidOperationException("A bank reversal transaction must retain one unique, exact reversed original journal.");
                }
                var bankJournalLines = journal.Lines.Where(x =>
                    x.GlAccountId == bankAccount.GlAccountId).ToList();
                if (bankJournalLines.Count != 1 ||
                    bankJournalLines[0].Debit != bankTransaction.Credit ||
                    bankJournalLines[0].Credit != bankTransaction.Debit ||
                    !string.Equals(bankJournalLines[0].Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
                    bankJournalLines[0].ExchangeRate <= 0m ||
                    Math.Abs(bankJournalLines[0].BaseDebit -
                        bankJournalLines[0].Debit * bankJournalLines[0].ExchangeRate) > 0.005m ||
                    Math.Abs(bankJournalLines[0].BaseCredit -
                        bankJournalLines[0].Credit * bankJournalLines[0].ExchangeRate) > 0.005m)
                    throw new InvalidOperationException("The bank transaction must retain exactly one correctly signed bank-control journal leg in the registered bank-account currency.");
                if (!string.Equals(bankAccount.Currency, line.Currency, StringComparison.OrdinalIgnoreCase) ||
                    bankTransaction.TransactionDate != line.TransactionDate ||
                    bankTransaction.Debit != line.Debit || bankTransaction.Credit != line.Credit ||
                    !string.Equals((bankTransaction.Reference ?? string.Empty).Trim(),
                        line.SourceDocumentReference.Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("The bank transaction must exactly match the cashbook row's posted date, debit, credit, currency and source document reference.");
                if (await _db.ExternalCashbookImportedTransactions.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.MatchedBankTransactionId == bankTransaction.Id &&
                    x.Status == ExternalCashbookTransactionStatus.MatchedToBank, token))
                    throw new InvalidOperationException("The bank transaction is already matched to another external cashbook row.");

                line.Status = ExternalCashbookTransactionStatus.MatchedToBank;
                line.MatchedBankTransactionId = bankTransaction.Id;
                line.MatchedBy = UserId;
                line.MatchedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "ExternalCashbookTransaction.MatchedToBank", "PublicSector",
                    nameof(ExternalCashbookImportedTransaction), line.Id, null,
                    new { line.MatchedBankTransactionId, line.MatchedBy, line.MatchedAt,
                        line.TransactionDate, line.Debit, line.Credit, line.Currency });
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
            return Ok(new { matched.Id, matched.Status, matched.MatchedBankTransactionId,
                matched.MatchedBy, matched.MatchedAt, IncludedInBudgetActuals = false });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "The bank transaction or cashbook row was concurrently matched. Refresh and review the current state." }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/match-ar-receipt")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> MatchArReceipt(Guid id, Guid transactionId,
        MatchExternalCashbookSourceRequest req, CancellationToken ct)
    {
        try
        {
            var matched = await _db.InTransactionAsync(async token =>
            {
                // Match and reversal must share the same company-configuration serialization point.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-actual-source:{CompanyId:N}:{PublicSectorBudgetActualSourceKind.ArReceipt}:{req.SourceRecordId:N}", token);
                await AcquireCashbookRowLocksAsync(transactionId, token);
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);
                await _db.AcquireTransactionLockAsync($"ipsas24-ar-receipt:{CompanyId:N}:{req.SourceRecordId:N}", token);
                var batch = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId && x.Status == ExternalCashbookImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An independently authenticated cashbook batch is required before AR matching.");
                if (batch.UploadedBy == UserId || batch.IndependentlyReviewedBy == UserId)
                    throw new InvalidOperationException("The uploader and independent source reviewer cannot perform AR matching.");
                var line = await _db.ExternalCashbookImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId && x.ImportBatchId == batch.Id &&
                    x.Status == ExternalCashbookTransactionStatus.Imported, token)
                    ?? throw new InvalidOperationException("An unmatched imported cashbook row was not found.");
                await EnsureTransactionNotCapturedAsBudgetActualAsync(line.Id, token);
                var receipt = await _db.ArReceipts.SingleOrDefaultAsync(x =>
                    x.Id == req.SourceRecordId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("AR receipt not found in this company.");
                await EnsureSourceRecordNotCapturedAsBudgetActualAsync(
                    PublicSectorBudgetActualSourceKind.ArReceipt, receipt.Id, token);
                var isReceiptDirection = batch.CreditsIncreaseBalance ? line.Credit > 0m : line.Debit > 0m;
                var receiptReference = receipt.Reference;
                var receiptJournal = receipt.JournalEntryId.HasValue
                    ? await GetActiveSourceJournalAsync(receipt.JournalEntryId.Value, JournalSource.AR,
                        receipt.ReceiptNo, receipt.ReceiptDate, token)
                    : null;
                if (!isReceiptDirection || receiptJournal == null ||
                    receipt.ReceiptDate != line.TransactionDate ||
                    receipt.Amount != (line.Debit + line.Credit) ||
                    !string.Equals(receipt.Currency, line.Currency, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(receiptReference) ||
                    !string.Equals(receiptReference.Trim(), line.SourceDocumentReference.Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("The AR receipt must be a posted receipt with matching inflow direction, date, amount, currency and exact source reference.");
                if (await _db.ExternalCashbookImportedTransactions.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.MatchedArReceiptId == receipt.Id, token))
                    throw new InvalidOperationException("The AR receipt is already linked to another external cashbook row.");
                line.Status = ExternalCashbookTransactionStatus.MatchedToArReceipt;
                line.MatchedArReceiptId = receipt.Id;
                line.MatchedBy = UserId;
                line.MatchedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "ExternalCashbookTransaction.MatchedToArReceipt", "PublicSector",
                    nameof(ExternalCashbookImportedTransaction), line.Id, null,
                    new { line.MatchedArReceiptId, line.MatchedBy, line.MatchedAt });
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
            return Ok(new { matched.Id, matched.Status, matched.MatchedArReceiptId,
                matched.MatchedBy, matched.MatchedAt, IncludedInBudgetActuals = false });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "The AR receipt or cashbook row was concurrently matched. Refresh and review the current state." }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/match-ap-payment")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> MatchApPayment(Guid id, Guid transactionId,
        MatchExternalCashbookSourceRequest req, CancellationToken ct)
    {
        try
        {
            var matched = await _db.InTransactionAsync(async token =>
            {
                // Match and reversal must share the same company-configuration serialization point.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-actual-source:{CompanyId:N}:{PublicSectorBudgetActualSourceKind.ApPayment}:{req.SourceRecordId:N}", token);
                await AcquireCashbookRowLocksAsync(transactionId, token);
                await _db.AcquireTransactionLockAsync($"external-cashbook-batch:{CompanyId:N}:{id:N}", token);
                await _db.AcquireTransactionLockAsync($"ipsas24-ap-payment:{CompanyId:N}:{req.SourceRecordId:N}", token);
                var batch = await _db.ExternalCashbookImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId && x.Status == ExternalCashbookImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An independently authenticated cashbook batch is required before AP matching.");
                if (batch.UploadedBy == UserId || batch.IndependentlyReviewedBy == UserId)
                    throw new InvalidOperationException("The uploader and independent source reviewer cannot perform AP matching.");
                var line = await _db.ExternalCashbookImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId && x.ImportBatchId == batch.Id &&
                    x.Status == ExternalCashbookTransactionStatus.Imported, token)
                    ?? throw new InvalidOperationException("An unmatched imported cashbook row was not found.");
                await EnsureTransactionNotCapturedAsBudgetActualAsync(line.Id, token);
                var payment = await _db.ApPayments.SingleOrDefaultAsync(x =>
                    x.Id == req.SourceRecordId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("AP payment not found in this company.");
                await EnsureSourceRecordNotCapturedAsBudgetActualAsync(
                    PublicSectorBudgetActualSourceKind.ApPayment, payment.Id, token);
                var isPaymentDirection = batch.CreditsIncreaseBalance ? line.Debit > 0m : line.Credit > 0m;
                var paymentReference = payment.BankReference;
                var paymentJournal = payment.JournalEntryId.HasValue
                    ? await GetActiveSourceJournalAsync(payment.JournalEntryId.Value, JournalSource.AP,
                        payment.PaymentNo, payment.PaymentDate, token)
                    : null;
                if (!isPaymentDirection || paymentJournal == null ||
                    payment.PaymentDate != line.TransactionDate ||
                    payment.Amount != (line.Debit + line.Credit) ||
                    !string.Equals(payment.Currency, line.Currency, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(paymentReference) ||
                    !string.Equals(paymentReference.Trim(), line.SourceDocumentReference.Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("The AP payment must be a posted payment with matching outflow direction, date, amount, currency and exact bank reference.");
                if (await _db.ExternalCashbookImportedTransactions.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.MatchedApPaymentId == payment.Id, token))
                    throw new InvalidOperationException("The AP payment is already linked to another external cashbook row.");
                line.Status = ExternalCashbookTransactionStatus.MatchedToApPayment;
                line.MatchedApPaymentId = payment.Id;
                line.MatchedBy = UserId;
                line.MatchedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "ExternalCashbookTransaction.MatchedToApPayment", "PublicSector",
                    nameof(ExternalCashbookImportedTransaction), line.Id, null,
                    new { line.MatchedApPaymentId, line.MatchedBy, line.MatchedAt });
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
            return Ok(new { matched.Id, matched.Status, matched.MatchedApPaymentId,
                matched.MatchedBy, matched.MatchedAt, IncludedInBudgetActuals = false });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "The AP payment or cashbook row was concurrently matched. Refresh and review the current state." }); }
    }

    [HttpGet("imports/{id:guid}")]
    [HasPermission(Permissions.PublicSectorBudgetOverride)]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var batch = await _db.ExternalCashbookImportBatches.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
        if (batch == null) return NotFound();
        var transactions = await _db.ExternalCashbookImportedTransactions.AsNoTracking()
            .Where(x => x.CompanyId == CompanyId && x.ImportBatchId == id)
            .OrderBy(x => x.SourceLineNumber)
            .Select(x => new { x.Id, x.ExternalTransactionId, x.TransactionDate, x.PostingDate,
                x.SourceDocumentReference, x.Description, x.Debit, x.Credit, x.Currency,
                x.ExternalAccountCode, x.IsReversal, x.OriginalTransactionId,
                x.SourceLineNumber, x.Status, x.MatchedBankTransactionId,
                x.MatchedArReceiptId, x.MatchedApPaymentId, x.MatchedBy, x.MatchedAt })
            .ToListAsync(ct);
        return Ok(new { batch.Id, batch.SourceSystemCode, batch.SourceSystemName,
            batch.SourceAccountCode, batch.StatementReference, batch.Currency,
            batch.CreditsIncreaseBalance, batch.PeriodStart, batch.PeriodEnd, batch.OpeningBalance, batch.ClosingBalance,
            batch.TotalDebits, batch.TotalCredits, batch.TransactionCount, batch.Sha256,
            batch.ByteLength, batch.ParserVersion, batch.Status,
            batch.IndependentEvidenceReference, batch.IndependentlyReviewedBy,
            batch.IndependentlyReviewedAt, IncludedInBudgetActuals = false, Transactions = transactions });
    }
    private static bool JournalReversesExactly(JournalEntry original, JournalEntry reversal) =>
        ReconciliationService.JournalReversesExactly(original, reversal);

    private Task AcquireCashbookRowLocksAsync(Guid transactionId, CancellationToken ct)
    {
        // Shared with PublicSectorService actual creation/certification and the transfer-pair
        // controller. This closes races between matching/exclusion, IPSAS actual capture and
        // internal-transfer reservation for the same imported cashbook row.
        return AcquireCashbookRowLocksCoreAsync(transactionId, ct);
    }

    private async Task AcquireCashbookRowLocksCoreAsync(Guid transactionId, CancellationToken ct)
    {
        await _db.AcquireTransactionLockAsync(
            $"public-sector-budget-actual-source:{CompanyId:N}:{PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction}:{transactionId:N}", ct);
        await _db.AcquireTransactionLockAsync(
            $"ipsas24-cashbook-transfer-row:{CompanyId:N}:{transactionId:N}", ct);
    }

    private async Task<JournalEntry?> GetActiveSourceJournalAsync(
        Guid journalId, JournalSource expectedSource, string expectedReference,
        DateTime expectedDate, CancellationToken ct)
    {
        var journal = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == journalId && x.CompanyId == CompanyId, ct);
        if (journal == null || journal.Source != expectedSource ||
            journal.Status != JournalStatus.Posted || journal.ReversalOfId.HasValue ||
            !string.Equals(journal.Reference, expectedReference, StringComparison.Ordinal) ||
            journal.EntryDate.Date != expectedDate.Date ||
            journal.Lines.Count < 2 ||
            Math.Abs(journal.Lines.Sum(x => x.BaseDebit) -
                journal.Lines.Sum(x => x.BaseCredit)) > 0.01m ||
            journal.Lines.Any(x => x.Debit < 0m || x.Credit < 0m ||
                x.BaseDebit < 0m || x.BaseCredit < 0m ||
                (x.Debit > 0m && x.Credit > 0m) ||
                (x.BaseDebit > 0m && x.BaseCredit > 0m) || x.ExchangeRate <= 0m ||
                Math.Abs(x.BaseDebit - Math.Round(x.Debit * x.ExchangeRate, 6,
                    MidpointRounding.AwayFromZero)) > 0.01m ||
                Math.Abs(x.BaseCredit - Math.Round(x.Credit * x.ExchangeRate, 6,
                    MidpointRounding.AwayFromZero)) > 0.01m))
            return null;

        if (await _db.JournalEntries.AsNoTracking().AnyAsync(x =>
            x.CompanyId == CompanyId && x.ReversalOfId == journal.Id, ct))
            return null;
        return journal;
    }

    private async Task EnsureSourceRecordNotCapturedAsBudgetActualAsync(
        PublicSectorBudgetActualSourceKind sourceKind, Guid sourceRecordId, CancellationToken ct)
    {
        if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
            x.CompanyId == CompanyId && x.SourceKind == sourceKind &&
            x.SourceRecordId == sourceRecordId &&
            x.Status != PublicSectorBudgetActualStatus.Rejected &&
            x.Status != PublicSectorBudgetActualStatus.Reversed, ct))
            throw new InvalidOperationException("The source record is already used by a public-sector budget actual and cannot be matched to a second cashbook source.");
    }

    private async Task EnsureTransactionNotCapturedAsBudgetActualAsync(Guid transactionId, CancellationToken ct)
    {
        var alreadyCaptured = await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
            x.CompanyId == CompanyId &&
            x.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
            (x.SourceRecordId == transactionId || x.ReversalSourceRecordId == transactionId) &&
            x.Status != PublicSectorBudgetActualStatus.Rejected &&
            x.Status != PublicSectorBudgetActualStatus.Reversed, ct);
        if (alreadyCaptured)
            throw new InvalidOperationException("A cashbook transaction already used by a budget actual cannot be matched or excluded. Reverse and independently certify the actual first.");
        if (await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
            x.CompanyId == CompanyId && x.Status != ExternalCashbookTransferPairStatus.Rejected &&
            (x.FromTransactionId == transactionId || x.ToTransactionId == transactionId), ct))
            throw new InvalidOperationException("A cashbook row reserved by a pending or approved transfer pair cannot be matched or excluded. Decide the transfer proposal first; an approved pair is retained as an internal transfer.");
    }


}
