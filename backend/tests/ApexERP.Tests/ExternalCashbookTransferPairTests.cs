using System.Security.Cryptography;
using System.Text;
using ApexERP.Domain.Entities;
using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ExternalCashbookTransferPairTests
{
    [PostgresFact]
    public async Task Approved_transfer_pair_preserves_source_rows_and_blocks_later_disposition_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var uploaderA = Guid.NewGuid();
        var uploaderB = Guid.NewGuid();
        var sourceReviewerA = Guid.NewGuid();
        var sourceReviewerB = Guid.NewGuid();
        var proposerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var outgoingId = Guid.NewGuid();
        var incomingId = Guid.NewGuid();
        var batchAId = Guid.NewGuid();
        var batchBId = Guid.NewGuid();
        var pairId = Guid.NewGuid();
        var transferWorkflowId = Guid.NewGuid();
        var sourceWorkflowAId = Guid.NewGuid();
        var sourceWorkflowBId = Guid.NewGuid();
        var transferReference = "TRF-2026-001";
        var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Transfer Pair MDA",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId, CompanyId = companyId, Name = "Transfer Approver",
                PermissionsJson = "[]", IsSystemRole = false
            });
            seed.Users.Add(new User
            {
                Id = approverId, CompanyId = companyId, RoleId = roleId,
                Email = "transfer.approver@example.test", PasswordHash = "test-only",
                FirstName = "Transfer", LastName = "Approver", IsActive = true
            });
            seed.Users.AddRange(
                new User
                {
                    Id = sourceReviewerA, CompanyId = companyId, RoleId = roleId,
                    Email = "source.reviewer.a@example.test", PasswordHash = "test-only",
                    FirstName = "Source", LastName = "Reviewer A", IsActive = true
                },
                new User
                {
                    Id = sourceReviewerB, CompanyId = companyId, RoleId = roleId,
                    Email = "source.reviewer.b@example.test", PasswordHash = "test-only",
                    FirstName = "Source", LastName = "Reviewer B", IsActive = true
                });

            var sourceBytesA = Encoding.UTF8.GetBytes("authenticated-source-account-A");
            var sourceBytesB = Encoding.UTF8.GetBytes("authenticated-source-account-B");
            seed.WorkflowRequests.AddRange(
                new WorkflowRequest
                {
                    Id = sourceWorkflowAId, CompanyId = companyId,
                    RequestType = "ExternalCashbookImportBatch", ReferenceId = batchAId,
                    ReferenceTable = nameof(ExternalCashbookImportBatch), SubmittedBy = uploaderA,
                    Amount = 25m, Status = WorkflowStatus.Approved, CreatedBy = uploaderA
                },
                new WorkflowRequest
                {
                    Id = sourceWorkflowBId, CompanyId = companyId,
                    RequestType = "ExternalCashbookImportBatch", ReferenceId = batchBId,
                    ReferenceTable = nameof(ExternalCashbookImportBatch), SubmittedBy = uploaderB,
                    Amount = 25m, Status = WorkflowStatus.Approved, CreatedBy = uploaderB
                });
            seed.WorkflowApprovals.AddRange(
                new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = sourceWorkflowAId, Tier = 1,
                    ApproverId = sourceReviewerA, Approved = true, Comments = "Bank source confirmed",
                    DecidedAt = DateTime.UtcNow, CreatedBy = sourceReviewerA
                },
                new WorkflowApproval
                {
                    CompanyId = companyId, WorkflowRequestId = sourceWorkflowBId, Tier = 1,
                    ApproverId = sourceReviewerB, Approved = true, Comments = "Bank source confirmed",
                    DecidedAt = DateTime.UtcNow, CreatedBy = sourceReviewerB
                });
            seed.ExternalCashbookImportBatches.AddRange(
                AuthenticatedBatch(companyId, batchAId, sourceWorkflowAId, uploaderA, sourceReviewerA,
                    "CASH-A", "STATEMENT-A", sourceBytesA, periodStart, periodEnd, 25m, 0m, 100m, 75m),
                AuthenticatedBatch(companyId, batchBId, sourceWorkflowBId, uploaderB, sourceReviewerB,
                    "CASH-B", "STATEMENT-B", sourceBytesB, periodStart, periodEnd, 0m, 25m, 40m, 65m));
            seed.ExternalCashbookImportedTransactions.AddRange(
                CashbookRow(companyId, outgoingId, batchAId, "OUT-1", transferReference, "CASH-A", 25m, 0m),
                CashbookRow(companyId, incomingId, batchBId, "IN-1", transferReference, "CASH-B", 0m, 25m));
            seed.WorkflowRequests.Add(new WorkflowRequest
            {
                Id = transferWorkflowId, CompanyId = companyId,
                RequestType = "ExternalCashbookTransferPair", ReferenceId = pairId,
                ReferenceTable = nameof(ExternalCashbookTransferPair), SubmittedBy = proposerId,
                CurrentApproverId = approverId, Amount = 25m,
                Status = WorkflowStatus.Pending, Notes = "TRANSFER-EVIDENCE-001",
                CreatedBy = proposerId
            });
            seed.ExternalCashbookTransferPairs.Add(new ExternalCashbookTransferPair
            {
                Id = pairId, CompanyId = companyId,
                FromTransactionId = outgoingId, ToTransactionId = incomingId,
                TransferReference = transferReference, Amount = 25m, Currency = "USD",
                EvidenceReference = "TRANSFER-EVIDENCE-001", ProposedBy = proposerId,
                ProposedAt = DateTime.UtcNow, WorkflowRequestId = transferWorkflowId,
                Status = ExternalCashbookTransferPairStatus.PendingApproval, CreatedBy = proposerId
            });
            await seed.SaveChangesAsync();
        }

        await using (var decision = db.NewContext(companyId))
        {
            decision.WorkflowApprovals.Add(new WorkflowApproval
            {
                CompanyId = companyId, WorkflowRequestId = transferWorkflowId, Tier = 0,
                ApproverId = approverId, Approved = true,
                Comments = "Both authenticated cashbook legs agree",
                DecidedAt = DateTime.UtcNow, CreatedBy = approverId
            });
            await decision.SaveChangesAsync();

            var workflow = await decision.WorkflowRequests.SingleAsync(x => x.Id == transferWorkflowId);
            workflow.Status = WorkflowStatus.Approved;
            await decision.SaveChangesAsync();

            var pair = await decision.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pairId);
            pair.Status = ExternalCashbookTransferPairStatus.Approved;
            pair.ApprovedBy = approverId;
            pair.ApprovedAt = DateTime.UtcNow;
            await decision.SaveChangesAsync();
        }

        await using (var verify = db.NewContext(companyId))
        {
            var pair = await verify.ExternalCashbookTransferPairs.SingleAsync(x => x.Id == pairId);
            Assert.Equal(ExternalCashbookTransferPairStatus.Approved, pair.Status);
            Assert.Equal(approverId, pair.ApprovedBy);
            Assert.Equal(ExternalCashbookTransactionStatus.Imported,
                (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == outgoingId)).Status);
            Assert.Equal(ExternalCashbookTransactionStatus.Imported,
                (await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == incomingId)).Status);

            var outgoing = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == outgoingId);
            outgoing.Status = ExternalCashbookTransactionStatus.Excluded;
            outgoing.ExclusionReason = "Attempted post-approval disposition change";
            outgoing.ExcludedBy = approverId;
            outgoing.ExcludedAt = DateTime.UtcNow;
            await Assert.ThrowsAsync<DbUpdateException>(() => verify.SaveChangesAsync());
        }
    }

    private static ExternalCashbookImportBatch AuthenticatedBatch(
        Guid companyId, Guid batchId, Guid workflowId, Guid uploaderId, Guid reviewerId,
        string accountCode, string statementReference, byte[] bytes,
        DateTime periodStart, DateTime periodEnd,
        decimal debits, decimal credits, decimal opening, decimal closing) => new()
    {
        Id = batchId, CompanyId = companyId,
        SourceSystemCode = "IFMIS", SourceSystemName = "IFMIS",
        SourceLedgerIdentifier = "LEDGER-01", SourceAccountCode = accountCode,
        StatementReference = statementReference, Currency = "USD",
        CreditsIncreaseBalance = true, PeriodStart = periodStart, PeriodEnd = periodEnd,
        OpeningBalance = opening, ClosingBalance = closing,
        TotalDebits = debits, TotalCredits = credits, TransactionCount = 1,
        OriginalFileName = statementReference + ".csv", MediaType = "text/csv",
        ParserVersion = "apex-ipsas24-cashbook-v1",
        Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
        ByteLength = bytes.LongLength, OriginalBytes = bytes,
        UploadedBy = uploaderId, UploadedAt = DateTime.UtcNow,
        ReviewWorkflowId = workflowId,
        IndependentEvidenceReference = "BANK-CONFIRM-" + statementReference,
        IndependentlyReviewedBy = reviewerId, IndependentlyReviewedAt = DateTime.UtcNow,
        Status = ExternalCashbookImportStatus.Authenticated, CreatedBy = uploaderId
    };

    private static ExternalCashbookImportedTransaction CashbookRow(
        Guid companyId, Guid rowId, Guid batchId, string externalId,
        string reference, string accountCode, decimal debit, decimal credit)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{externalId}|{reference}|{debit}|{credit}"))).ToLowerInvariant();
        return new ExternalCashbookImportedTransaction
        {
            Id = rowId, CompanyId = companyId, ImportBatchId = batchId,
            ExternalTransactionId = externalId,
            TransactionDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            PostingDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc),
            SourceDocumentReference = reference, Description = "Inter-account transfer",
            Debit = debit, Credit = credit, Currency = "USD",
            ExternalAccountCode = accountCode, SourceLineNumber = 2,
            TransactionFingerprint = fingerprint,
            Status = ExternalCashbookTransactionStatus.Imported
        };
    }
}
