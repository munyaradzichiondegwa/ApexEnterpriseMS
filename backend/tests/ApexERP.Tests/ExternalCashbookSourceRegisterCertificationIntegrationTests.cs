using System.Security.Cryptography;
using System.Text;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

/// <summary>
/// Exercises the registered external-cashbook path through source approval, immutable import
/// validation, source controls, record reconciliation and independent register certification.
/// </summary>
public sealed class ExternalCashbookSourceRegisterCertificationIntegrationTests
{
    [PostgresFact]
    public async Task External_cashbook_without_internal_source_uuid_can_complete_register_certification()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var budgetVersionId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var glAccountId = Guid.NewGuid();
        var budgetLineId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var sourceReviewerId = Guid.NewGuid();
        var uploaderId = Guid.NewGuid();
        var authenticatorId = Guid.NewGuid();
        var exclusionOfficerId = Guid.NewGuid();
        var reconciliationPreparerId = Guid.NewGuid();
        var reconciliationReviewerId = Guid.NewGuid();
        var attestationPreparerId = Guid.NewGuid();
        var certifierId = Guid.NewGuid();
        var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "External cashbook certification test",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD",
                IsPublicSectorEntity = true
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "Cashbook certification role",
                PermissionsJson = "[]",
                IsSystemRole = false
            });
            User NewUser(Guid id, string suffix) => new()
            {
                Id = id,
                CompanyId = companyId,
                RoleId = roleId,
                Email = $"cashbook-cert-{suffix}@example.test",
                PasswordHash = "test-only",
                FirstName = "Cashbook",
                LastName = suffix,
                IsActive = true
            };
            seed.Users.AddRange(
                NewUser(preparerId, "preparer"),
                NewUser(sourceReviewerId, "source-reviewer"),
                NewUser(uploaderId, "uploader"),
                NewUser(authenticatorId, "authenticator"),
                NewUser(exclusionOfficerId, "exclusion-officer"),
                NewUser(reconciliationPreparerId, "reconciliation-preparer"),
                NewUser(reconciliationReviewerId, "reconciliation-reviewer"),
                NewUser(attestationPreparerId, "attestation-preparer"),
                NewUser(certifierId, "certifier"));
            seed.GlAccounts.Add(new GlAccount
            {
                Id = glAccountId, CompanyId = companyId, Code = "CASH-01",
                Name = "External cashbook mapped income", Type = GlAccountType.Income,
                Currency = "USD", IsActive = true, IsPostable = true,
                CashFlowCategory = CashFlowCategory.Operating
            });
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId, CompanyId = companyId, Code = "VOTE-01",
                Name = "Cashbook test vote", Level = FundCentreLevel.Vote,
                FinancialYear = 2026, AppropriationAmount = 100m
            });
            seed.PublicSectorBudgetVersions.Add(new PublicSectorBudgetVersion
            {
                Id = budgetVersionId,
                CompanyId = companyId,
                FinancialYear = 2026,
                VersionNumber = 1,
                Kind = PublicSectorBudgetVersionKind.Original,
                Status = PublicSectorBudgetVersionStatus.Approved,
                Currency = "USD",
                AccountingBasis = AccountingBasis.Cash,
                ClassificationBasis = "IPSAS cash economic classification",
                EntityScope = "External cashbook certification test",
                PeriodStart = periodStart,
                PeriodEnd = periodEnd,
                AuthorityReference = "TEST-APPROPRIATION-2026",
                ApprovedBy = sourceReviewerId,
                ApprovedAt = DateTime.UtcNow
            });
            seed.PublicSectorBudgetVersionLines.Add(new PublicSectorBudgetVersionLine
            {
                Id = budgetLineId, CompanyId = companyId, BudgetVersionId = budgetVersionId,
                FundCentreId = fundCentreId, GlAccountId = glAccountId, LineNumber = 1,
                Description = "External cashbook receipts", ClassificationCode = "REV-01",
                Amount = 100m
            });
            await seed.SaveChangesAsync();
        }

        await using var serviceDb = db.NewContext(companyId, preparerId);
        var service = new PublicSectorService(serviceDb, new AuditService(serviceDb));
        var expected = await service.CreateExpectedCashSourceAsync(
            companyId, budgetVersionId, "ExternalCashbook", "CASH-01", "General ledger cashbook",
            null, true, periodStart, periodEnd, preparerId,
            externalSourceSystemCode: "ERP-GL",
            externalLedgerIdentifier: "LEDGER-01",
            externalAccountCode: "CASH-01",
            externalCurrency: "USD",
            externalCreditsIncreaseBalance: true,
            sourceOwnerName: "Finance Director",
            sourceOwnerRole: "Delegated cashbook owner",
            sourceOwnerWorkContact: "finance.director@example.test",
            sourceOwnerAuthorityEvidenceReference: "SIGNED-DELEGATION-REF-001");
        await service.SubmitExpectedCashSourceAsync(companyId, expected.Id, preparerId);
        await service.ApproveExpectedCashSourceAsync(companyId, expected.Id, sourceReviewerId);

        const string csvHeader =
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId";
        var bytes = Encoding.UTF8.GetBytes(csvHeader + "\n" +
            "TX-001,2026-01-15T00:00:00Z,,EXT-REF-001,Receipt,0,10,USD,CASH-01,false,\n" +
            "TX-002,2026-01-20T00:00:00Z,,EXT-REF-002,Excluded movement,0,5,USD,CASH-01,false,");
        var parsed = ExternalCashbookCsvParser.Parse(bytes, "USD", periodStart, periodEnd,
            0m, 15m, 100m, 115m, 2, true);
        var parsedRow = parsed.Transactions.Single(x => x.ExternalTransactionId == "TX-001");
        var excludedParsedRow = parsed.Transactions.Single(x => x.ExternalTransactionId == "TX-002");
        var batchId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var rowId = Guid.NewGuid();
        var excludedRowId = Guid.NewGuid();
        var batchHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        await using (var importSeed = db.NewContext(companyId, uploaderId))
        {
            importSeed.WorkflowRequests.Add(new WorkflowRequest
            {
                Id = workflowId,
                CompanyId = companyId,
                RequestType = "ExternalCashbookImportBatch",
                ReferenceId = batchId,
                ReferenceTable = nameof(ExternalCashbookImportBatch),
                SubmittedBy = uploaderId,
                Amount = 15m,
                Status = WorkflowStatus.Approved,
                CreatedBy = uploaderId
            });
            importSeed.WorkflowApprovals.Add(new WorkflowApproval
            {
                CompanyId = companyId,
                WorkflowRequestId = workflowId,
                Tier = 1,
                ApproverId = authenticatorId,
                Approved = true,
                Comments = "Independent source-owner confirmation",
                DecidedAt = DateTime.UtcNow,
                CreatedBy = authenticatorId
            });
            importSeed.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
            {
                Id = batchId,
                CompanyId = companyId,
                ExpectedCashSourceId = expected.Id,
                SourceSystemCode = "ERP-GL",
                SourceSystemName = "ERP general ledger",
                SourceLedgerIdentifier = "LEDGER-01",
                SourceAccountCode = "CASH-01",
                StatementReference = "STATEMENT-2026-01",
                Currency = "USD",
                CreditsIncreaseBalance = true,
                PeriodStart = periodStart,
                PeriodEnd = periodEnd,
                OpeningBalance = 100m,
                ClosingBalance = 115m,
                TotalDebits = 0m,
                TotalCredits = 15m,
                TransactionCount = 2,
                OriginalFileName = "cashbook.csv",
                MediaType = "text/csv",
                ParserVersion = ExternalCashbookCsvParser.ParserVersion,
                Sha256 = batchHash,
                ByteLength = bytes.LongLength,
                OriginalBytes = bytes,
                UploadedBy = uploaderId,
                UploadedAt = DateTime.UtcNow,
                ReviewWorkflowId = workflowId,
                IndependentEvidenceReference = "SOURCE-CONFIRMATION-001",
                IndependentlyReviewedBy = authenticatorId,
                IndependentlyReviewedAt = DateTime.UtcNow,
                Status = ExternalCashbookImportStatus.Authenticated,
                CreatedBy = uploaderId
            });
            importSeed.ExternalCashbookImportedTransactions.Add(new ExternalCashbookImportedTransaction
            {
                Id = rowId,
                CompanyId = companyId,
                ImportBatchId = batchId,
                ExternalTransactionId = parsedRow.ExternalTransactionId,
                TransactionDate = parsedRow.TransactionDate,
                PostingDate = parsedRow.PostingDate,
                SourceDocumentReference = parsedRow.SourceDocumentReference,
                Description = parsedRow.Description,
                Debit = parsedRow.Debit,
                Credit = parsedRow.Credit,
                Currency = parsedRow.Currency,
                ExternalAccountCode = parsedRow.ExternalAccountCode,
                IsReversal = parsedRow.IsReversal,
                OriginalTransactionId = parsedRow.OriginalTransactionId,
                SourceLineNumber = parsedRow.SourceLineNumber,
                TransactionFingerprint = parsedRow.TransactionFingerprint,
                Status = ExternalCashbookTransactionStatus.Imported,
                CreatedBy = uploaderId
            });
            importSeed.ExternalCashbookImportedTransactions.Add(new ExternalCashbookImportedTransaction
            {
                Id = excludedRowId, CompanyId = companyId, ImportBatchId = batchId,
                ExternalTransactionId = excludedParsedRow.ExternalTransactionId,
                TransactionDate = excludedParsedRow.TransactionDate,
                PostingDate = excludedParsedRow.PostingDate,
                SourceDocumentReference = excludedParsedRow.SourceDocumentReference,
                Description = excludedParsedRow.Description,
                Debit = excludedParsedRow.Debit, Credit = excludedParsedRow.Credit,
                Currency = excludedParsedRow.Currency, ExternalAccountCode = excludedParsedRow.ExternalAccountCode,
                IsReversal = excludedParsedRow.IsReversal, OriginalTransactionId = excludedParsedRow.OriginalTransactionId,
                SourceLineNumber = excludedParsedRow.SourceLineNumber,
                TransactionFingerprint = excludedParsedRow.TransactionFingerprint,
                Status = ExternalCashbookTransactionStatus.Excluded,
                ExclusionReason = "Separately evidenced non-budget cash movement",
                ExcludedBy = exclusionOfficerId, ExcludedAt = DateTime.UtcNow, CreatedBy = uploaderId
            });
            await importSeed.SaveChangesAsync();
        }

        var submission = await service.CreateCashSourceSubmissionAsync(
            companyId, expected.Id, 2, 15m, 100m, 115m, "USD",
            "Authenticated external cashbook control reconciliation", preparerId);
        await service.SubmitCashSourceSubmissionAsync(companyId, submission.Id, preparerId);
        await service.ReviewCashSourceSubmissionAsync(companyId, submission.Id, sourceReviewerId,
            true, "Source count, control total and balances independently confirmed.");
        var actual = await service.CreateBudgetExecutionActualAsync(
            companyId, budgetVersionId, budgetLineId,
            PublicSectorBudgetActualEventKind.CashReceipt,
            PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction,
            rowId, parsedRow.TransactionDate, CashFlowCategory.Operating,
            reconciliationPreparerId);
        await service.SubmitBudgetExecutionActualAsync(companyId, actual.Id, reconciliationPreparerId);
        var certifiedActual = await service.CertifyBudgetExecutionActualAsync(
            companyId, actual.Id, certifierId);
        Assert.Equal(PublicSectorBudgetActualStatus.Certified, certifiedActual.Status);
        Assert.Equal(10m, certifiedActual.SourceAmount);

        await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
            rowId, "EXT-REF-001", actual.Id, false, null, reconciliationPreparerId);
        await service.AddCashSourceReconciliationLineAsync(companyId, submission.Id,
            excludedRowId, "EXT-REF-002", null, true,
            "Excluded under approved cash classification workpaper WP-EXT-001.",
            reconciliationPreparerId);
        await service.SubmitCashSourceRecordReconciliationAsync(
            companyId, submission.Id, reconciliationPreparerId);
        await service.ReviewCashSourceRecordReconciliationAsync(
            companyId, submission.Id, reconciliationReviewerId, true,
            "Every external source record is allocated or explicitly excluded.");

        var attestation = await service.CreateExpectedCashSourceRegisterAttestationAsync(
            companyId, budgetVersionId, 1, "External cashbook certification test",
            "Signed register of all expected external and internal cash sources",
            attestationPreparerId);
        await service.SubmitExpectedCashSourceRegisterAttestationAsync(
            companyId, attestation.Id, attestationPreparerId);
        var certified = await service.ReviewExpectedCashSourceRegisterAttestationAsync(
            companyId, attestation.Id, certifierId, true,
            "External source identity and documentary authority evidence independently confirmed.");

        Assert.Equal("Certified", certified.Status);
        Assert.Equal(certifierId, certified.CertifiedBy);
        Assert.NotNull(certified.CertifiedAt);
        Assert.True(await service.HasCompleteCashSourceRegisterAsync(companyId, budgetVersionId));
        await using var verify = db.NewContext(companyId);
        Assert.Equal(2, await verify.PublicSectorCashSourceReconciliationLines
            .CountAsync(x => x.CashSourceSubmissionId == submission.Id));
        Assert.Single(await verify.PublicSectorBudgetExecutionActuals
            .Where(x => x.SourceRecordId == rowId && x.Status == PublicSectorBudgetActualStatus.Certified)
            .ToListAsync());
    }
}
