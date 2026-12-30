using System.Globalization;
using System.Security.Cryptography;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

public sealed record UploadBankStatementRequest(
    Guid BankAccountId,
    string SourceInstitution,
    string SourceAccountReference,
    string StatementReference,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal TotalDebits,
    decimal TotalCredits,
    int TransactionCount,
    IFormFile File);

public sealed record AuthenticateBankStatementRequest(string ConfirmationReference);
public sealed record AuthenticateBankStatementProviderRequest(
    string ProviderCode, BankStatementOriginAuthenticationMethod AuthenticationMethod,
    string ProviderEvidenceReference);
public sealed record MatchBankStatementTransactionRequest(Guid BankTransactionId);
public sealed record ExcludeBankStatementTransactionRequest(string Reason);

[Route("api/v1/bank-statements")]
public sealed class BankStatementImportController : ApiControllerBase
{
    private const long MaxUploadBytes = 10 * 1024 * 1024;
    private readonly ApexErpDbContext _db;
    private readonly ApprovalChainService _approvals;
    private readonly AuditService _audit;
    private readonly BankStatementOriginVerifierRegistry _originVerifiers;

    public BankStatementImportController(ApexErpDbContext db, ApprovalChainService approvals,
        AuditService audit, BankStatementOriginVerifierRegistry originVerifiers)
    {
        _db = db;
        _approvals = approvals;
        _audit = audit;
        _originVerifiers = originVerifiers;
    }

    [HttpGet("imports")]
    [HasPermission(Permissions.CashBankRead)]
    public async Task<IActionResult> GetImports(CancellationToken ct)
    {
        var batches = await _db.BankStatementImportBatches.AsNoTracking()
            .Where(x => x.CompanyId == CompanyId)
            .OrderByDescending(x => x.UploadedAt)
            .Select(x => new
            {
                x.Id, x.BankAccountId, x.SourceInstitution, x.SourceAccountReference,
                x.StatementReference, x.PeriodStart, x.PeriodEnd, x.OpeningBalance,
                x.ClosingBalance, x.TotalDebits, x.TotalCredits, x.TransactionCount,
                x.OriginalFileName, x.Sha256, x.ByteLength, x.UploadedBy, x.UploadedAt,
                x.AuthenticationMethod, x.AuthenticationWorkflowId, x.AuthenticatedBy,
                x.AuthenticatedAt, x.Status, x.CompletenessCertifiedBy, x.CompletenessCertifiedAt
            }).ToListAsync(ct);
        return Ok(batches);
    }

    [HttpGet("imports/{id:guid}")]
    [HasPermission(Permissions.CashBankRead)]
    public async Task<IActionResult> GetImport(Guid id, CancellationToken ct)
    {
        var batch = await _db.BankStatementImportBatches.AsNoTracking()
            .Where(x => x.Id == id && x.CompanyId == CompanyId)
            .Select(x => new
            {
                x.Id, x.BankAccountId, x.SourceInstitution, x.SourceAccountReference,
                x.StatementReference, x.PeriodStart, x.PeriodEnd, x.OpeningBalance,
                x.ClosingBalance, x.TotalDebits, x.TotalCredits, x.TransactionCount,
                x.OriginalFileName, x.Sha256, x.ByteLength, x.UploadedBy, x.UploadedAt,
                x.AuthenticationMethod, x.AuthenticationWorkflowId, x.AuthenticatedBy,
                x.AuthenticatedAt, x.Status, x.CompletenessCertifiedBy, x.CompletenessCertifiedAt
            }).FirstOrDefaultAsync(ct);
        if (batch == null) return NotFound();
        var transactions = await _db.BankStatementImportedTransactions.AsNoTracking()
            .Where(x => x.CompanyId == CompanyId && x.ImportBatchId == id)
            .OrderBy(x => x.SourceLineNumber)
            .Select(x => new
            {
                x.Id, x.ExternalTransactionId, x.TransactionDate, x.Description,
                x.Reference, x.Debit, x.Credit, x.Currency, x.SourceLineNumber,
                x.Status, x.MatchedBankTransactionId, x.MatchedBy, x.MatchedAt,
                x.ExclusionReason, x.ExcludedBy, x.ExcludedAt
            }).ToListAsync(ct);
        return Ok(new { batch, transactions });
    }

    /// <summary>Imports a strict UTF-8 CSV. The original bytes are retained and hashed, but the
    /// batch remains unauthenticated until an independent bank-confirmation approval is completed.</summary>
    [HttpPost("imports")]
    [Consumes("multipart/form-data")]
    [HasPermission(Permissions.CashBankWrite)]
    public async Task<IActionResult> Upload([FromForm] UploadBankStatementRequest req, CancellationToken ct)
    {
        if (req.File == null || req.File.Length <= 0 || req.File.Length > MaxUploadBytes)
            return BadRequest(new { error = "Upload a non-empty statement CSV no larger than 10 MB." });
        if (req.PeriodStart.Kind != DateTimeKind.Utc || req.PeriodEnd.Kind != DateTimeKind.Utc ||
            req.PeriodStart >= req.PeriodEnd)
            return BadRequest(new { error = "Statement period boundaries must be valid UTC timestamps." });
        if (string.IsNullOrWhiteSpace(req.SourceInstitution) || req.SourceInstitution.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(req.SourceAccountReference) || req.SourceAccountReference.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(req.StatementReference) || req.StatementReference.Trim().Length > 160)
            return BadRequest(new { error = "Bank institution, account reference and statement reference are required and must not exceed 160 characters." });

        try
        {
            await using var stream = new MemoryStream((int)req.File.Length);
            await req.File.CopyToAsync(stream, ct);
            var originalBytes = stream.ToArray();
            var sha = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant();
            var mediaType = string.IsNullOrWhiteSpace(req.File.ContentType)
                ? "text/csv" : req.File.ContentType.Trim();
            var fileName = Path.GetFileName(req.File.FileName.Replace((char)92, '/'));
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "bank-statement.csv";
            if (fileName.Length > 255 || mediaType.Length > 128)
                return BadRequest(new { error = "File name or media type exceeds the supported metadata length." });

            var batch = await _db.InTransactionAsync(async token =>
            {
                // The company configuration lock must precede every document/source lock.
                // This import creates currency-bearing evidence included in the configuration guard.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"ipsas24-bank-statement:{CompanyId:N}:{req.BankAccountId:N}", token);
                var bankAccount = await _db.BankAccounts.SingleOrDefaultAsync(x =>
                    x.Id == req.BankAccountId && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank account not found in this company.");
                if (!string.Equals(bankAccount.BankName, req.SourceInstitution.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(bankAccount.AccountNo, req.SourceAccountReference.Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("Statement institution and account reference must match the registered bank account.");
                if (await _db.BankStatementImportBatches.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.BankAccountId == bankAccount.Id &&
                    x.Status != BankStatementImportStatus.Rejected &&
                    x.PeriodStart < req.PeriodEnd && x.PeriodEnd > req.PeriodStart, token))
                    throw new InvalidOperationException("Statement periods for the same bank account cannot overlap. Resolve or formally replace the existing batch first.");
                if (await _db.BankStatementImportBatches.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.BankAccountId == bankAccount.Id &&
                    x.StatementReference == req.StatementReference.Trim(), token))
                    throw new InvalidOperationException("This statement reference has already been imported for the bank account.");

                var parsed = BankStatementCsvParser.Parse(
                    originalBytes, bankAccount.Currency, req.PeriodStart, req.PeriodEnd,
                    req.TotalDebits, req.TotalCredits, req.OpeningBalance, req.ClosingBalance,
                    req.TransactionCount);
                var externalIds = parsed.Transactions.Select(x => x.ExternalTransactionId).ToArray();
                var fingerprints = parsed.Transactions.Select(x => x.TransactionFingerprint).ToArray();
                if (await _db.BankStatementImportedTransactions.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.BankAccountId == bankAccount.Id &&
                    (externalIds.Contains(x.ExternalTransactionId) ||
                     fingerprints.Contains(x.TransactionFingerprint)), token))
                    throw new InvalidOperationException("The statement contains a transaction identifier or fingerprint already imported for this bank account.");

                var envelope = new BankStatementEvidenceEnvelope(
                    CompanyId, Guid.NewGuid(), bankAccount.AccountNo, req.StatementReference.Trim(),
                    req.PeriodStart, req.PeriodEnd, originalBytes, originalBytes.Length,
                    mediaType, BankStatementCsvParser.ParserVersion, sha,
                    BankStatementAuthenticationMethod.UnverifiedUpload, false, null);
                var integrity = BankStatementEvidenceValidator.ValidateIntegrity(
                    envelope, new HashSet<Guid>(), new HashSet<string>());
                if (!integrity.IsValid)
                    throw new InvalidOperationException(integrity.Reason);

                var item = new BankStatementImportBatch
                {
                    Id = envelope.ImportBatchId, CompanyId = CompanyId, BankAccountId = bankAccount.Id,
                    SourceInstitution = req.SourceInstitution.Trim(),
                    SourceAccountReference = req.SourceAccountReference.Trim(),
                    StatementReference = req.StatementReference.Trim(),
                    PeriodStart = req.PeriodStart, PeriodEnd = req.PeriodEnd,
                    OpeningBalance = req.OpeningBalance, ClosingBalance = req.ClosingBalance,
                    TotalDebits = parsed.TotalDebits, TotalCredits = parsed.TotalCredits,
                    TransactionCount = parsed.Transactions.Count,
                    OriginalFileName = fileName, MediaType = mediaType,
                    ParserVersion = BankStatementCsvParser.ParserVersion,
                    Sha256 = integrity.Sha256!, ByteLength = integrity.ByteLength,
                    OriginalBytes = originalBytes, UploadedBy = UserId, UploadedAt = DateTime.UtcNow,
                    AuthenticationMethod = BankStatementOriginAuthenticationMethod.UnverifiedUpload,
                    Status = BankStatementImportStatus.PendingAuthentication, CreatedBy = UserId
                };
                _db.BankStatementImportBatches.Add(item);
                foreach (var row in parsed.Transactions)
                    _db.BankStatementImportedTransactions.Add(new BankStatementImportedTransaction
                    {
                        CompanyId = CompanyId, ImportBatchId = item.Id, BankAccountId = bankAccount.Id,
                        ExternalTransactionId = row.ExternalTransactionId, TransactionDate = row.TransactionDate,
                        Description = row.Description, Reference = row.Reference,
                        Debit = row.Debit, Credit = row.Credit, Currency = row.Currency,
                        SourceLineNumber = row.SourceLineNumber,
                        TransactionFingerprint = row.TransactionFingerprint,
                        Status = BankStatementImportedTransactionStatus.Imported,
                        CreatedBy = UserId
                    });
                _audit.Record(CompanyId, UserId, "BankStatementImportBatch.Uploaded", "Banking",
                    nameof(BankStatementImportBatch), item.Id, null,
                    new { item.BankAccountId, item.StatementReference, item.PeriodStart, item.PeriodEnd,
                        item.TransactionCount, item.TotalDebits, item.TotalCredits, item.Sha256,
                        item.ByteLength, item.ParserVersion, Authentication = "UnverifiedUpload" });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(new
            {
                batch.Id, batch.StatementReference, batch.Status, batch.TransactionCount,
                batch.TotalDebits, batch.TotalCredits, batch.Sha256, batch.ByteLength,
                AuthenticationRequired = true
            });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "A duplicate statement, transaction identity or concurrent import was detected. No partial import was retained." }); }
    }

    [HttpPost("imports/{id:guid}/submit-authentication")]
    [HasPermission(Permissions.CashBankWrite)]
    public async Task<IActionResult> SubmitAuthentication(Guid id, CancellationToken ct)
    {
        try
        {
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                var batch = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank statement import batch not found.");
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                if (batch.Status != BankStatementImportStatus.PendingAuthentication ||
                    batch.UploadedBy != UserId || batch.AuthenticationWorkflowId.HasValue)
                    throw new InvalidOperationException("Only the uploader may submit an unsubmitted, unauthenticated statement batch for independent bank confirmation.");
                var workflow = await _approvals.SubmitForApprovalAsync(CompanyId,
                    "BankStatementImportBatch", batch.Id, nameof(BankStatementImportBatch),
                    UserId, batch.TotalDebits + batch.TotalCredits, null,
                    batch.StatementReference, token);
                batch.AuthenticationWorkflowId = workflow.Id;
                await _db.SaveChangesAsync(token);
                return Ok(new { batch.Id, batch.Status, batch.AuthenticationWorkflowId });
            }, ct);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>Authenticates only through independent human confirmation. Trusted API and
    /// digital-signature methods remain disabled until their server-side verifiers are configured.</summary>
    [HttpGet("authentication-providers")]
    [HasPermission(Permissions.CashBankRead)]
    public IActionResult GetConfiguredAuthenticationProviders() =>
        Ok(_originVerifiers.GetConfiguredProviders());

    /// <summary>
    /// Authenticates a statement through a registered server-side bank API or digital-signature
    /// verifier. No provider is enabled merely by submitting a provider code or evidence string.
    /// </summary>
    [HttpPost("imports/{id:guid}/authenticate-provider")]
    [HasPermission(Permissions.ControlsBankRecCertify)]
    public async Task<IActionResult> AuthenticateProvider(
        Guid id, AuthenticateBankStatementProviderRequest req, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(req.ProviderEvidenceReference))
                throw new InvalidOperationException("A provider-side statement or verification reference is required.");
            if (req.AuthenticationMethod is not BankStatementOriginAuthenticationMethod.TrustedBankApi and
                not BankStatementOriginAuthenticationMethod.VerifiedDigitalSignature)
                throw new InvalidOperationException("Only configured bank API or digital-signature providers can use this endpoint.");

            // Read the immutable statement snapshot first. Do not hold a database transaction
            // or advisory lock while making a network call to the bank/provider.
            var snapshot = await _db.BankStatementImportBatches.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == id && x.CompanyId == CompanyId, ct)
                ?? throw new InvalidOperationException("Bank statement import batch not found.");
            if (snapshot.Status != BankStatementImportStatus.PendingAuthentication ||
                !snapshot.AuthenticationWorkflowId.HasValue || snapshot.UploadedBy == UserId)
                throw new InvalidOperationException("An independent approver must authenticate a submitted, unauthenticated batch.");
            var workflow = await _db.WorkflowRequests.AsNoTracking().Include(x => x.Approvals).SingleOrDefaultAsync(x =>
                x.Id == snapshot.AuthenticationWorkflowId.Value && x.CompanyId == CompanyId &&
                x.RequestType == "BankStatementImportBatch" && x.ReferenceId == snapshot.Id &&
                x.Status == WorkflowStatus.Approved &&
                x.Approvals.Any(a => a.Approved && a.ApproverId == UserId), ct)
                ?? throw new InvalidOperationException("An approved independent bank-confirmation workflow is required.");
            if (workflow.SubmittedBy == UserId || snapshot.UploadedBy == UserId)
                throw new InvalidOperationException("The uploader or workflow submitter cannot authenticate the statement.");
            var bankAccount = await _db.BankAccounts.AsNoTracking().SingleAsync(x =>
                x.Id == snapshot.BankAccountId && x.CompanyId == CompanyId, ct);
            if (!string.Equals(bankAccount.AccountNo, snapshot.SourceAccountReference, StringComparison.Ordinal) ||
                !string.Equals(bankAccount.BankName, snapshot.SourceInstitution, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The registered bank account identity no longer matches the imported statement metadata.");
            var providerRequest = new BankStatementOriginVerificationRequest(
                CompanyId, snapshot.BankAccountId, snapshot.SourceInstitution, bankAccount.AccountNo,
                snapshot.StatementReference, snapshot.PeriodStart, snapshot.PeriodEnd, snapshot.Sha256,
                snapshot.ByteLength, snapshot.OriginalBytes, req.ProviderEvidenceReference.Trim());
            var providerResult = await _originVerifiers.VerifyAsync(
                req.ProviderCode, req.AuthenticationMethod, providerRequest, ct);
            var method = req.AuthenticationMethod switch
            {
                BankStatementOriginAuthenticationMethod.TrustedBankApi => BankStatementAuthenticationMethod.TrustedBankApi,
                BankStatementOriginAuthenticationMethod.VerifiedDigitalSignature => BankStatementAuthenticationMethod.VerifiedDigitalSignature,
                _ => throw new InvalidOperationException("Unsupported provider authentication method.")
            };
            var evidenceValidation = BankStatementEvidenceValidator.ValidateProvider(
                new BankStatementEvidenceEnvelope(
                    CompanyId, snapshot.Id, bankAccount.AccountNo, snapshot.StatementReference,
                    snapshot.PeriodStart, snapshot.PeriodEnd, snapshot.OriginalBytes, snapshot.ByteLength,
                    snapshot.MediaType, snapshot.ParserVersion, snapshot.Sha256, method, false,
                    providerResult.EvidenceReference),
                new HashSet<Guid>(), new HashSet<string>(), providerResult);
            if (!evidenceValidation.IsValid)
                throw new InvalidOperationException(evidenceValidation.Reason);

            var batch = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                var item = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank statement import batch not found.");
                if (item.Status != BankStatementImportStatus.PendingAuthentication ||
                    item.AuthenticationWorkflowId != snapshot.AuthenticationWorkflowId ||
                    item.Sha256 != snapshot.Sha256 || item.ByteLength != snapshot.ByteLength ||
                    item.BankAccountId != snapshot.BankAccountId)
                    throw new InvalidOperationException("The statement changed while provider verification was in progress. Restart authentication against the current immutable batch.");
                var approvedWorkflow = await _db.WorkflowRequests.Include(x => x.Approvals).SingleOrDefaultAsync(x =>
                    x.Id == item.AuthenticationWorkflowId.Value && x.CompanyId == CompanyId &&
                    x.RequestType == "BankStatementImportBatch" && x.ReferenceId == item.Id &&
                    x.Status == WorkflowStatus.Approved &&
                    x.Approvals.Any(a => a.Approved && a.ApproverId == UserId), token)
                    ?? throw new InvalidOperationException("The independent approval is no longer valid.");
                if (approvedWorkflow.SubmittedBy == UserId || item.UploadedBy == UserId)
                    throw new InvalidOperationException("The uploader or workflow submitter cannot authenticate the statement.");
                var currentBankAccount = await _db.BankAccounts.SingleAsync(x =>
                    x.Id == item.BankAccountId && x.CompanyId == CompanyId, token);
                if (!string.Equals(currentBankAccount.AccountNo, snapshot.SourceAccountReference, StringComparison.Ordinal) ||
                    !string.Equals(currentBankAccount.BankName, snapshot.SourceInstitution, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The registered bank account identity changed while provider verification was in progress.");
                item.AuthenticationMethod = req.AuthenticationMethod;
                item.AuthenticationEvidenceReference = providerResult.EvidenceReference;
                item.AuthenticationProviderCode = providerResult.ProviderCode;
                item.ProviderVerifiedSha256 = providerResult.VerifiedSha256;
                item.AuthenticatedBy = UserId;
                item.AuthenticatedAt = DateTime.UtcNow;
                item.Status = BankStatementImportStatus.Authenticated;
                _audit.Record(CompanyId, UserId, "BankStatementImportBatch.ProviderAuthenticated", "Banking",
                    nameof(BankStatementImportBatch), item.Id,
                    new { Status = BankStatementImportStatus.PendingAuthentication },
                    new { item.Status, item.AuthenticationMethod, item.AuthenticationProviderCode,
                        item.AuthenticationEvidenceReference, item.ProviderVerifiedSha256,
                        item.AuthenticatedBy, item.AuthenticatedAt });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(new { batch.Id, batch.Status, batch.AuthenticationMethod,
                batch.AuthenticationProviderCode, batch.AuthenticationEvidenceReference,
                batch.ProviderVerifiedSha256, batch.AuthenticatedBy, batch.AuthenticatedAt });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/authenticate")]
    [HasPermission(Permissions.ControlsBankRecCertify)]
    public async Task<IActionResult> Authenticate(Guid id, AuthenticateBankStatementRequest req, CancellationToken ct)
    {
        try
        {
            var batch = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                var item = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token)
                    ?? throw new InvalidOperationException("Bank statement import batch not found.");
                if (item.Status != BankStatementImportStatus.PendingAuthentication ||
                    !item.AuthenticationWorkflowId.HasValue || item.UploadedBy == UserId)
                    throw new InvalidOperationException("An independent approver must authenticate a submitted, unauthenticated batch.");
                if (string.IsNullOrWhiteSpace(req.ConfirmationReference) || req.ConfirmationReference.Trim().Length > 1000)
                    throw new InvalidOperationException("A bank confirmation evidence reference is required.");
                var workflow = await _db.WorkflowRequests.Include(x => x.Approvals).SingleOrDefaultAsync(x =>
                    x.Id == item.AuthenticationWorkflowId.Value && x.CompanyId == CompanyId &&
                    x.RequestType == "BankStatementImportBatch" && x.ReferenceId == item.Id &&
                    x.Status == WorkflowStatus.Approved &&
                    x.Approvals.Any(a => a.Approved && a.ApproverId == UserId), token)
                    ?? throw new InvalidOperationException("An approved independent bank-confirmation workflow is required.");
                if (workflow.SubmittedBy == UserId || item.UploadedBy == UserId)
                    throw new InvalidOperationException("The uploader or workflow submitter cannot authenticate the statement.");
                var bankAccount = await _db.BankAccounts.SingleAsync(x =>
                    x.Id == item.BankAccountId && x.CompanyId == CompanyId, token);
                var evidenceValidation = BankStatementEvidenceValidator.Validate(
                    new BankStatementEvidenceEnvelope(
                        CompanyId, item.Id, bankAccount.AccountNo, item.StatementReference,
                        item.PeriodStart, item.PeriodEnd, item.OriginalBytes, item.ByteLength,
                        item.MediaType, item.ParserVersion, item.Sha256,
                        BankStatementAuthenticationMethod.IndependentBankConfirmation, true,
                        req.ConfirmationReference.Trim()),
                    new HashSet<Guid>(), new HashSet<string>());
                if (!evidenceValidation.IsValid)
                    throw new InvalidOperationException(evidenceValidation.Reason);
                item.AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation;
                item.AuthenticationEvidenceReference = req.ConfirmationReference.Trim();
                item.AuthenticationProviderCode = null;
                item.ProviderVerifiedSha256 = null;
                item.AuthenticatedBy = UserId;
                item.AuthenticatedAt = DateTime.UtcNow;
                item.Status = BankStatementImportStatus.Authenticated;
                _audit.Record(CompanyId, UserId, "BankStatementImportBatch.Authenticated", "Banking",
                    nameof(BankStatementImportBatch), item.Id,
                    new { Status = BankStatementImportStatus.PendingAuthentication },
                    new { item.Status, item.AuthenticationMethod, item.AuthenticationEvidenceReference,
                        item.AuthenticatedBy, item.AuthenticatedAt });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(new { batch.Id, batch.Status, batch.AuthenticationMethod, batch.AuthenticatedBy, batch.AuthenticatedAt });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/match")]
    [HasPermission(Permissions.ControlsBankRecCertify)]
    public async Task<IActionResult> MatchTransaction(Guid id, Guid transactionId,
        MatchBankStatementTransactionRequest req, CancellationToken ct)
    {
        try
        {
            var matched = await _db.InTransactionAsync(async token =>
            {
                // Keep statement matching in the same company-wide serialization domain as
                // journal posting/reversal and bank-account currency/configuration changes.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-actual-source:{CompanyId:N}:{PublicSectorBudgetActualSourceKind.BankTransaction}:{req.BankTransactionId:N}", token);
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                await _db.AcquireTransactionLockAsync($"bank-transaction:{CompanyId:N}:{req.BankTransactionId:N}", token);
                var batch = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId &&
                    x.Status == BankStatementImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An independently authenticated statement batch is required before reconciliation.");
                if (batch.UploadedBy == UserId || batch.AuthenticatedBy == UserId)
                    throw new InvalidOperationException("The uploader and authenticator cannot perform transaction matching.");
                var statementLine = await _db.BankStatementImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId &&
                    x.ImportBatchId == batch.Id &&
                    (x.Status == BankStatementImportedTransactionStatus.Imported ||
                     x.Status == BankStatementImportedTransactionStatus.Excluded), token)
                    ?? throw new InvalidOperationException("Unmatched or quarantined imported statement transaction not found.");
                var bankTransaction = await _db.BankTransactions.SingleOrDefaultAsync(x =>
                    x.Id == req.BankTransactionId && x.CompanyId == CompanyId &&
                    x.BankAccountId == batch.BankAccountId, token)
                    ?? throw new InvalidOperationException("Bank transaction not found for the statement bank account.");
                if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                    x.CompanyId == CompanyId &&
                    x.SourceKind == PublicSectorBudgetActualSourceKind.BankTransaction &&
                    x.SourceRecordId == bankTransaction.Id &&
                    x.Status != PublicSectorBudgetActualStatus.Rejected &&
                    x.Status != PublicSectorBudgetActualStatus.Reversed, token))
                    throw new InvalidOperationException("The bank transaction is already allocated to a public-sector budget actual and cannot be matched again.");
                if (bankTransaction.IsReconciled || bankTransaction.MatchedStatementLineHash.HasValue ||
                    await _db.ExternalCashbookImportedTransactions.AnyAsync(x =>
                        x.CompanyId == CompanyId &&
                        x.MatchedBankTransactionId == bankTransaction.Id &&
                        x.Status == ExternalCashbookTransactionStatus.MatchedToBank, token))
                    throw new InvalidOperationException("The bank transaction is already reconciled or allocated to an external cashbook row.");
                if (!bankTransaction.JournalEntryId.HasValue)
                    throw new InvalidOperationException("The bank transaction lacks a posted journal.");
                var journal = await _db.JournalEntries.Include(x => x.Lines).SingleAsync(x =>
                    x.Id == bankTransaction.JournalEntryId.Value && x.CompanyId == CompanyId, token);
                var sourceReversalRows = !journal.ReversalOfId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                        x.CompanyId == CompanyId && x.ReversalOfId == journal.Id).ToListAsync(token)
                    : new List<JournalEntry>();
                var sourceReversal = sourceReversalRows.Count == 1 ? sourceReversalRows[0] : null;
                var originalJournal = journal.ReversalOfId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.Id == journal.ReversalOfId.Value, token)
                    : null;
                var reversalCashbookInPeriod = sourceReversal != null &&
                    await _db.BankTransactions.AnyAsync(x => x.CompanyId == CompanyId &&
                        x.BankAccountId == batch.BankAccountId && x.JournalEntryId == sourceReversal.Id &&
                        x.TransactionDate >= batch.PeriodStart && x.TransactionDate < batch.PeriodEnd, token);
                var originalJournalValidAtStatementEnd = sourceReversalRows.Count == 0
                    ? journal.Status == JournalStatus.Posted
                    : sourceReversalRows.Count == 1 && sourceReversal != null &&
                        journal.Status == JournalStatus.Reversed &&
                        JournalReversesExactly(journal, sourceReversal) &&
                        (sourceReversal.EntryDate >= batch.PeriodEnd || reversalCashbookInPeriod);
                var journalPosted = journal.Status == JournalStatus.Posted && journal.ReversalOfId.HasValue
                    ? originalJournal != null &&
                        await _db.JournalEntries.CountAsync(x =>
                            x.CompanyId == CompanyId && x.ReversalOfId == originalJournal.Id, token) == 1 &&
                        JournalReversesExactly(originalJournal, journal)
                    : !journal.ReversalOfId.HasValue && originalJournalValidAtStatementEnd;
                var account = await _db.BankAccounts.SingleAsync(x =>
                    x.Id == batch.BankAccountId && x.CompanyId == CompanyId, token);
                if (journal.Source == JournalSource.AP)
                {
                    var isPaymentReversal = journal.ReversalOfId.HasValue;
                    var paymentJournalId = journal.ReversalOfId ?? journal.Id;
                    var payment = await _db.ApPayments.SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.JournalEntryId == paymentJournalId, token);
                    var referenceIsExact = payment != null && (isPaymentReversal
                        ? !string.IsNullOrWhiteSpace(bankTransaction.Reference)
                        : string.Equals(payment.BankReference ?? payment.PaymentNo,
                            bankTransaction.Reference ?? string.Empty, StringComparison.Ordinal));
                    var amountDirectionIsExact = payment != null && (isPaymentReversal
                        ? bankTransaction.Debit == 0m && bankTransaction.Credit == payment.Amount
                        : bankTransaction.Debit == payment.Amount && bankTransaction.Credit == 0m);
                    if (payment == null || journal.Reference != payment.PaymentNo ||
                        payment.BankAccountId != account.Id ||
                        (!isPaymentReversal && payment.PaymentDate.Date != bankTransaction.TransactionDate.Date) ||
                        (isPaymentReversal && (originalJournal == null ||
                            originalJournal.Status != JournalStatus.Reversed ||
                            !JournalReversesExactly(originalJournal, journal))) ||
                        !amountDirectionIsExact ||
                        !string.Equals(payment.Currency, account.Currency, StringComparison.OrdinalIgnoreCase) ||
                        !referenceIsExact)
                        throw new InvalidOperationException("The AP cashbook transaction is not linked to its exact same-company payment or payment-reversal source.");
                }
                else if (journal.Source == JournalSource.AR)
                {
                    var receipt = await _db.ArReceipts.SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.JournalEntryId == journal.Id, token);
                    var expectedReference = receipt == null || string.IsNullOrWhiteSpace(receipt.Reference)
                        ? receipt?.ReceiptNo : receipt.Reference.Trim();
                    if (receipt == null || journal.Reference != receipt.ReceiptNo ||
                        receipt.BankAccountId != account.Id ||
                        receipt.ReceiptDate.Date != bankTransaction.TransactionDate.Date ||
                        receipt.Amount != bankTransaction.Credit || bankTransaction.Debit != 0m ||
                        !string.Equals(receipt.Currency, account.Currency, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(expectedReference, bankTransaction.Reference ?? string.Empty, StringComparison.Ordinal))
                        throw new InvalidOperationException("The AR cashbook transaction is not linked to its exact same-company posted receipt source.");
                }
                var bankJournalLines = await _db.JournalLines.Where(x =>
                    x.JournalEntryId == bankTransaction.JournalEntryId.Value &&
                    x.GlAccountId == account.GlAccountId).ToListAsync(token);
                // BankTransaction stores the bank-statement sign convention (debits are
                // outflows); the bank GL account stores the opposite accounting direction.
                var bankJournalLineIsExact = bankJournalLines.Count == 1 &&
                    bankJournalLines[0].Debit == bankTransaction.Credit &&
                    bankJournalLines[0].Credit == bankTransaction.Debit &&
                    string.Equals(bankJournalLines[0].Currency, account.Currency, StringComparison.OrdinalIgnoreCase) &&
                    bankJournalLines[0].ExchangeRate > 0m &&
                    Math.Abs(bankJournalLines[0].BaseDebit -
                        bankJournalLines[0].Debit * bankJournalLines[0].ExchangeRate) <= 0.005m &&
                    Math.Abs(bankJournalLines[0].BaseCredit -
                        bankJournalLines[0].Credit * bankJournalLines[0].ExchangeRate) <= 0.005m;
                if (!journalPosted || journal.EntryDate.Date != bankTransaction.TransactionDate.Date ||
                    !bankJournalLineIsExact ||
                    bankTransaction.TransactionDate.Date != statementLine.TransactionDate.Date ||
                    bankTransaction.Debit != statementLine.Debit ||
                    bankTransaction.Credit != statementLine.Credit ||
                    !string.Equals(account.Currency, statementLine.Currency, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals((bankTransaction.Reference ?? string.Empty).Trim(),
                        (statementLine.Reference ?? string.Empty).Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("Bank transaction does not have an exact posted journal movement on its registered bank GL account, or does not exactly match the imported statement date, amount, currency and reference.");
                var priorStatus = statementLine.Status;
                var priorExclusion = new
                {
                    statementLine.ExclusionReason,
                    statementLine.ExcludedBy,
                    statementLine.ExcludedAt
                };
                bankTransaction.IsReconciled = true;
                bankTransaction.MatchedStatementLineHash = statementLine.Id;
                statementLine.Status = BankStatementImportedTransactionStatus.Matched;
                statementLine.MatchedBankTransactionId = bankTransaction.Id;
                statementLine.MatchedBy = UserId;
                statementLine.MatchedAt = DateTime.UtcNow;
                // A reviewed exclusion is a quarantine decision, not permission to omit a
                // statement row from completeness. A later independent exact match may resolve it.
                statementLine.ExclusionReason = null;
                statementLine.ExcludedBy = null;
                statementLine.ExcludedAt = null;
                _audit.Record(CompanyId, UserId, "BankStatementTransaction.Matched", "Banking",
                    nameof(BankStatementImportedTransaction), statementLine.Id,
                    new { PriorStatus = priorStatus, PriorExclusion = priorExclusion },
                    new { statementLine.Status, statementLine.MatchedBankTransactionId,
                        statementLine.MatchedBy, statementLine.MatchedAt });
                await _db.SaveChangesAsync(token);
                return statementLine;
            }, ct);
            return Ok(matched);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/transactions/{transactionId:guid}/exclude")]
    [HasPermission(Permissions.ControlsBankRecCertify)]
    public async Task<IActionResult> ExcludeTransaction(Guid id, Guid transactionId,
        ExcludeBankStatementTransactionRequest req, CancellationToken ct)
    {
        try
        {
            var excluded = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                var batch = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId &&
                    x.Status == BankStatementImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An authenticated statement batch is required.");
                if (batch.UploadedBy == UserId || batch.AuthenticatedBy == UserId)
                    throw new InvalidOperationException("The uploader and authenticator cannot independently exclude statement transactions.");
                if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length > 1000)
                    throw new InvalidOperationException("An independently reviewed exclusion reason is required.");
                var line = await _db.BankStatementImportedTransactions.SingleOrDefaultAsync(x =>
                    x.Id == transactionId && x.CompanyId == CompanyId &&
                    x.ImportBatchId == batch.Id && x.Status == BankStatementImportedTransactionStatus.Imported, token)
                    ?? throw new InvalidOperationException("Unmatched imported statement transaction not found.");
                line.Status = BankStatementImportedTransactionStatus.Excluded;
                line.ExclusionReason = req.Reason.Trim();
                line.ExcludedBy = UserId;
                line.ExcludedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "BankStatementTransaction.Excluded", "Banking",
                    nameof(BankStatementImportedTransaction), line.Id, null,
                    new { line.Status, line.ExclusionReason, line.ExcludedBy, line.ExcludedAt });
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
            return Ok(excluded);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("imports/{id:guid}/certify-completeness")]
    [HasPermission(Permissions.ControlsBankRecCertify)]
    public async Task<IActionResult> CertifyCompleteness(Guid id, CancellationToken ct)
    {
        try
        {
            var batch = await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"bank-statement-batch:{CompanyId:N}:{id:N}", token);
                var item = await _db.BankStatementImportBatches.SingleOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId &&
                    x.Status == BankStatementImportStatus.Authenticated, token)
                    ?? throw new InvalidOperationException("An authenticated statement batch is required.");
                if (item.UploadedBy == UserId || item.AuthenticatedBy == UserId)
                    throw new InvalidOperationException("The uploader and authenticator cannot certify statement completeness.");
                var lines = await _db.BankStatementImportedTransactions.Where(x =>
                    x.CompanyId == CompanyId && x.ImportBatchId == item.Id).ToListAsync(token);
                if (lines.Count != item.TransactionCount ||
                    lines.Any(x => x.Status != BankStatementImportedTransactionStatus.Matched ||
                        x.MatchedBy == null || x.MatchedAt == null || !x.MatchedBankTransactionId.HasValue))
                    throw new InvalidOperationException("Every imported statement row must be matched one-to-one to a posted bank-ledger transaction. Quarantined exclusions cannot certify source completeness.");
                if (lines.Any(x => x.MatchedBy == UserId))
                    throw new InvalidOperationException("The completeness certifier cannot certify their own transaction matching.");
                var totalDebits = lines.Sum(x => x.Debit);
                var totalCredits = lines.Sum(x => x.Credit);
                if (totalDebits != item.TotalDebits || totalCredits != item.TotalCredits ||
                    item.OpeningBalance + totalCredits - totalDebits != item.ClosingBalance)
                    throw new InvalidOperationException("Imported transaction totals no longer reconcile to the authenticated statement control totals.");

                var bankTransactions = await _db.BankTransactions.Where(x =>
                    x.CompanyId == CompanyId && x.BankAccountId == item.BankAccountId &&
                    x.TransactionDate >= item.PeriodStart && x.TransactionDate < item.PeriodEnd).ToListAsync(token);
                var matchedIds = lines.Select(x => x.MatchedBankTransactionId!.Value).ToHashSet();
                if (matchedIds.Count != lines.Count)
                    throw new InvalidOperationException("Each imported statement row must map to a different cashbook transaction.");
                var bankTransactionsById = bankTransactions.ToDictionary(x => x.Id);
                if (lines.Any(line =>
                    !bankTransactionsById.TryGetValue(line.MatchedBankTransactionId!.Value, out var bankTransaction) ||
                    !bankTransaction.IsReconciled ||
                    bankTransaction.MatchedStatementLineHash != line.Id ||
                    bankTransaction.TransactionDate != line.TransactionDate ||
                    bankTransaction.Debit != line.Debit || bankTransaction.Credit != line.Credit ||
                    !string.Equals(bankTransaction.Reference?.Trim() ?? string.Empty,
                        line.Reference?.Trim() ?? string.Empty, StringComparison.Ordinal)))
                    throw new InvalidOperationException("Every imported statement row must still map one-to-one to its exact reconciled cashbook transaction.");

                // Cashbook items that have not yet cleared the bank are valid outstanding
                // reconciling items. Revalidate only the transactions actually matched to
                // this statement, not every cashbook movement in the statement period.
                var bankAccount = await _db.BankAccounts.SingleAsync(x =>
                    x.CompanyId == CompanyId && x.Id == item.BankAccountId, token);
                if (bankTransactions.Any(x => !x.JournalEntryId.HasValue))
                    throw new InvalidOperationException("Every cashbook movement in the statement period must retain its posted source journal; unjournaled legacy or external rows cannot be certified as outstanding reconciling items.");
                var sourceJournalIds = bankTransactions.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
                var sourceJournals = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == CompanyId && sourceJournalIds.Contains(x.Id)).ToListAsync(token);
                var sourceJournalsById = sourceJournals.ToDictionary(x => x.Id);
                var originalJournalIds = sourceJournals.Where(x => x.ReversalOfId.HasValue)
                    .Select(x => x.ReversalOfId!.Value).Distinct().ToArray();
                var originalJournals = originalJournalIds.Length == 0
                    ? new List<JournalEntry>()
                    : await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                        x.CompanyId == CompanyId && originalJournalIds.Contains(x.Id)).ToListAsync(token);
                var originalJournalsById = originalJournals.ToDictionary(x => x.Id);
                var apPaymentSourceJournalIds = sourceJournalIds.Concat(originalJournalIds).Distinct().ToArray();
                var sourceApPayments = await _db.ApPayments.Where(x =>
                    x.CompanyId == CompanyId && x.JournalEntryId.HasValue &&
                    apPaymentSourceJournalIds.Contains(x.JournalEntryId.Value))
                    .Select(x => new { x.JournalEntryId, x.PaymentNo, x.PaymentDate, x.Currency,
                        x.Amount, x.BankAccountId, x.BankReference }).ToListAsync(token);
                var sourceApPaymentsByJournal = ToUniqueEvidenceDictionary(
                    sourceApPayments, x => x.JournalEntryId!.Value,
                    "More than one AP payment record references the same cashbook source journal.");
                var sourceArReceipts = await _db.ArReceipts.Where(x =>
                    x.CompanyId == CompanyId && x.JournalEntryId.HasValue &&
                    sourceJournalIds.Contains(x.JournalEntryId.Value))
                    .Select(x => new { x.JournalEntryId, x.ReceiptNo, x.ReceiptDate, x.Currency,
                        x.Amount, x.BankAccountId, x.Reference }).ToListAsync(token);
                var sourceArReceiptsByJournal = ToUniqueEvidenceDictionary(
                    sourceArReceipts, x => x.JournalEntryId!.Value,
                    "More than one AR receipt record references the same cashbook source journal.");
                var reversalEvidence = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == CompanyId && x.Status == JournalStatus.Posted &&
                    x.ReversalOfId.HasValue && sourceJournalIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(token);
                var reversalsByOriginalId = ToUniqueEvidenceDictionary(
                    reversalEvidence, x => x.ReversalOfId!.Value,
                    "A cashbook source journal has more than one posted reversal; the reversal chain is ambiguous.");
                var matchedLinesByBankTransaction = lines.ToDictionary(
                    x => x.MatchedBankTransactionId!.Value);

                // Validate the entire cashbook population, not only rows that cleared the
                // bank. Unmatched movements are legitimate reconciling items only when their
                // exact AP/AR source and active posted bank-control journal remain intact.
                foreach (var bankTransaction in bankTransactions)
                {
                    if (!sourceJournalsById.TryGetValue(bankTransaction.JournalEntryId!.Value, out var journal) ||
                        journal.Source == JournalSource.YearEnd ||
                        journal.EntryDate.Date != bankTransaction.TransactionDate.Date)
                        throw new InvalidOperationException("A cashbook movement no longer has its exact source journal on the transaction date.");
                    var isJournalReversal = journal.ReversalOfId.HasValue;
                    if (isJournalReversal)
                    {
                        if (!originalJournalsById.TryGetValue(journal.ReversalOfId!.Value, out var original) ||
                            !JournalReversesExactly(original, journal))
                            throw new InvalidOperationException("A cashbook reversal movement has no exact posted original journal and reversal chain.");
                    }
                    else if (reversalsByOriginalId.TryGetValue(journal.Id, out var reversal))
                    {
                        var reversalMovementPresent = bankTransactions.Any(x =>
                            x.JournalEntryId == reversal.Id &&
                            x.TransactionDate.Date == reversal.EntryDate.Date);
                        if (journal.Status != JournalStatus.Reversed || reversal.Status != JournalStatus.Posted ||
                            reversal.Source != journal.Source || reversal.Reference != journal.Reference ||
                            reversal.EntryDate.Date < journal.EntryDate.Date ||
                            !JournalReversesExactly(journal, reversal) ||
                            reversal.EntryDate < item.PeriodEnd && !reversalMovementPresent)
                            throw new InvalidOperationException("A cashbook source journal was reversed within the statement period without its matching reversal cashbook movement, or has an invalid reversal chain.");
                    }
                    else if (journal.Status != JournalStatus.Posted)
                        throw new InvalidOperationException("A cashbook source journal is not posted and has no valid reversal evidence.");

                    if (journal.Source == JournalSource.AP)
                    {
                        var paymentJournalId = journal.ReversalOfId ?? journal.Id;
                        if (!sourceApPaymentsByJournal.TryGetValue(paymentJournalId, out var payment) ||
                            journal.Reference != payment.PaymentNo ||
                            payment.BankAccountId != bankAccount.Id ||
                            (isJournalReversal
                                ? bankTransaction.Debit != 0m || bankTransaction.Credit != payment.Amount ||
                                    string.IsNullOrWhiteSpace(bankTransaction.Reference)
                                : payment.PaymentDate.Date != bankTransaction.TransactionDate.Date ||
                                    payment.Amount != bankTransaction.Debit || bankTransaction.Credit != 0m ||
                                    !string.Equals(payment.BankReference ?? payment.PaymentNo,
                                        bankTransaction.Reference ?? string.Empty, StringComparison.Ordinal)) ||
                            !string.Equals(payment.Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("A cashbook AP movement no longer agrees with its exact same-company payment or payment-reversal source.");
                    }
                    else if (journal.Source == JournalSource.AR)
                    {
                        if (!sourceArReceiptsByJournal.TryGetValue(journal.Id, out var receipt) ||
                            journal.Reference != receipt.ReceiptNo ||
                            receipt.BankAccountId != bankAccount.Id ||
                            receipt.ReceiptDate.Date != bankTransaction.TransactionDate.Date ||
                            receipt.Amount != bankTransaction.Credit || bankTransaction.Debit != 0m ||
                            !string.Equals(receipt.Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(string.IsNullOrWhiteSpace(receipt.Reference)
                                    ? receipt.ReceiptNo : receipt.Reference.Trim(),
                                bankTransaction.Reference ?? string.Empty, StringComparison.Ordinal))
                            throw new InvalidOperationException("A cashbook AR movement no longer agrees with its exact same-company receipt source.");
                    }

                    var bankLines = journal.Lines.Where(x => x.GlAccountId == bankAccount.GlAccountId).ToList();
                    if (bankLines.Count != 1 ||
                        bankLines[0].Debit != bankTransaction.Credit ||
                        bankLines[0].Credit != bankTransaction.Debit ||
                        !string.Equals(bankLines[0].Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
                        bankLines[0].ExchangeRate <= 0m ||
                        Math.Abs(bankLines[0].BaseDebit -
                            bankLines[0].Debit * bankLines[0].ExchangeRate) > 0.005m ||
                        Math.Abs(bankLines[0].BaseCredit -
                            bankLines[0].Credit * bankLines[0].ExchangeRate) > 0.005m)
                        throw new InvalidOperationException("A cashbook movement's bank-control journal leg is no longer exact.");

                    if (matchedLinesByBankTransaction.TryGetValue(bankTransaction.Id, out var statementLine) &&
                        !string.Equals(bankAccount.Currency, statementLine.Currency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A matched statement row no longer agrees with the registered bank-account currency.");
                }

                item.Status = BankStatementImportStatus.Certified;
                item.CompletenessCertifiedBy = UserId;
                item.CompletenessCertifiedAt = DateTime.UtcNow;
                _audit.Record(CompanyId, UserId, "BankStatementImportBatch.CompletenessCertified", "Banking",
                    nameof(BankStatementImportBatch), item.Id,
                    new { Status = BankStatementImportStatus.Authenticated },
                    new { item.Status, item.CompletenessCertifiedBy, item.CompletenessCertifiedAt,
                        MatchedCount = lines.Count(x => x.Status == BankStatementImportedTransactionStatus.Matched),
                        ExcludedCount = lines.Count(x => x.Status == BankStatementImportedTransactionStatus.Excluded) });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
            return Ok(new { batch.Id, batch.Status, batch.CompletenessCertifiedBy, batch.CompletenessCertifiedAt });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        private static Dictionary<TKey, TValue> ToUniqueEvidenceDictionary<TKey, TValue>(
            IEnumerable<TValue> values, Func<TValue, TKey> keySelector, string duplicateMessage)
            where TKey : notnull
        {
            var groups = values.GroupBy(keySelector).ToList();
            if (groups.Any(group => group.Count() != 1))
                throw new InvalidOperationException(duplicateMessage);
            return groups.ToDictionary(group => group.Key, group => group.Single());
        }

        private static bool JournalReversesExactly(JournalEntry original, JournalEntry reversal) =>
            ReconciliationService.JournalReversesExactly(original, reversal);

    }
