using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ApexERP.API.Controllers;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class ExternalCashbookUploadWorkflowIntegrationTests
{
    private static readonly DateTime PeriodStart = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PeriodEnd = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime SourceRegisterPeriodEnd = new(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ExternalCashbookImportController Controller(
        ApexErpDbContext db, Guid companyId, Guid userId)
    {
        var controller = new ExternalCashbookImportController(
            db, new ApprovalChainService(db), new AuditService(db));
        var http = new DefaultHttpContext();
        http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("sub", userId.ToString("D")),
            new Claim("company_id", companyId.ToString("D")),
            new Claim("permissions", Permissions.PublicSectorBudgetOverride)
        }, "integration-test"));
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static async Task<IActionResult> UploadAsync(
        TestDb db, Guid companyId, Guid userId, Guid expectedCashSourceId,
        byte[] bytes, string statementReference, string sourceSystemCode = "ERP-GL",
        DateTime? periodStart = null, DateTime? periodEnd = null,
        decimal openingBalance = 100m, decimal closingBalance = 110m,
        decimal totalDebits = 0m, decimal totalCredits = 10m,
        string currency = "USD", bool creditsIncreaseBalance = true)
    {
        await using var context = db.NewContext(companyId, userId);
        using var stream = new MemoryStream(bytes);
        var file = new FormFile(stream, 0, bytes.Length, "File", "cashbook.csv")
        {
            Headers = new HeaderDictionary(),
            ContentType = "text/csv"
        };
        var request = new UploadExternalCashbookRequest(
            sourceSystemCode, "ERP General Ledger", "CASH-01", statementReference, currency,
            periodStart ?? PeriodStart, periodEnd ?? PeriodEnd,
            openingBalance, closingBalance, totalDebits, totalCredits, 1, creditsIncreaseBalance,
            file, expectedCashSourceId, "LEDGER-01");
        return await Controller(context, companyId, userId).Upload(request, CancellationToken.None);
    }

    [PostgresFact]
    public async Task External_cashbook_upload_is_immutable_and_requires_independent_workflow_authentication()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var budgetVersionId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var glAccountId = Guid.NewGuid();
        var budgetLineId = Guid.NewGuid();
        var sourcePreparerId = Guid.NewGuid();
        var sourceReviewerId = Guid.NewGuid();
        var uploaderId = Guid.NewGuid();
        var importReviewerId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "External cashbook upload workflow test",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD",
                IsPublicSectorEntity = true
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "External cashbook workflow role",
                PermissionsJson = "[]",
                IsSystemRole = false
            });

            User NewUser(Guid id, string suffix) => new()
            {
                Id = id,
                CompanyId = companyId,
                RoleId = roleId,
                Email = $"cashbook-upload-{suffix}@example.test",
                PasswordHash = "test-only",
                FirstName = "Cashbook",
                LastName = suffix,
                IsActive = true
            };
            seed.Users.AddRange(
                NewUser(sourcePreparerId, "source-preparer"),
                NewUser(sourceReviewerId, "source-reviewer"),
                NewUser(uploaderId, "uploader"),
                NewUser(importReviewerId, "import-reviewer"));
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId,
                CompanyId = companyId,
                Code = "VOTE-CASH-01",
                Name = "External cashbook test vote",
                Level = FundCentreLevel.Vote,
                FinancialYear = 2026,
                AppropriationAmount = 100m
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = glAccountId,
                CompanyId = companyId,
                Code = "CASH-REV-01",
                Name = "External cashbook test revenue",
                Type = GlAccountType.Income,
                Currency = "USD",
                IsActive = true,
                IsPostable = true,
                CashFlowCategory = CashFlowCategory.Operating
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
                EntityScope = "External cashbook upload workflow test",
                PeriodStart = PeriodStart,
                PeriodEnd = SourceRegisterPeriodEnd,
                AuthorityReference = "TEST-APPROPRIATION-2026",
                ApprovedBy = sourceReviewerId,
                ApprovedAt = DateTime.UtcNow
            });
            seed.PublicSectorBudgetVersionLines.Add(new PublicSectorBudgetVersionLine
            {
                Id = budgetLineId,
                CompanyId = companyId,
                BudgetVersionId = budgetVersionId,
                FundCentreId = fundCentreId,
                GlAccountId = glAccountId,
                LineNumber = 1,
                Description = "External cashbook receipts",
                ClassificationCode = "REV-01",
                Amount = 100m
            });
            await seed.SaveChangesAsync();
        }

        Guid expectedCashSourceId;
        await using (var sourceDb = db.NewContext(companyId, sourcePreparerId))
        {
            var sourceService = new PublicSectorService(sourceDb, new AuditService(sourceDb));
            var expected = await sourceService.CreateExpectedCashSourceAsync(
                companyId, budgetVersionId, "ExternalCashbook", "CASH-01", "General ledger cashbook",
                null, true, PeriodStart, SourceRegisterPeriodEnd, sourcePreparerId,
                externalSourceSystemCode: "ERP-GL",
                externalLedgerIdentifier: "LEDGER-01",
                externalAccountCode: "CASH-01",
                externalCurrency: "USD",
                externalCreditsIncreaseBalance: true,
                sourceOwnerName: "Finance Director",
                sourceOwnerRole: "Delegated cashbook owner",
                sourceOwnerWorkContact: "finance.director@example.test",
                sourceOwnerAuthorityEvidenceReference: "SIGNED-DELEGATION-REF-001");
            await sourceService.SubmitExpectedCashSourceAsync(companyId, expected.Id, sourcePreparerId);
            await sourceService.ApproveExpectedCashSourceAsync(companyId, expected.Id, sourceReviewerId);
            expectedCashSourceId = expected.Id;
            Assert.Equal("Approved", expected.Status);
            Assert.Equal("DocumentaryEvidenceReviewed", expected.SourceOwnerAuthorityReviewStatus);
            Assert.Equal(sourceReviewerId, expected.SourceOwnerAuthorityReviewedBy);

            var approvalService = new ApprovalChainService(sourceDb);
            await approvalService.CreateChainAsync(
                companyId, "External cashbook independent review", "ExternalCashbookImportBatch",
                0m, null, new List<(int TierOrder, Guid ApproverRoleId, int SlaHours)>
                {
                    (1, roleId, 24)
                });
        }

        var csv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-UPLOAD-001,2026-01-15T00:00:00Z,,EXT-REF-001,Receipt,0,10,USD,CASH-01,false,");
        var expectedHash = Convert.ToHexString(SHA256.HashData(csv)).ToLowerInvariant();

        var concurrentUploads = await Task.WhenAll(
            UploadAsync(db, companyId, uploaderId, expectedCashSourceId, csv, "STATEMENT-2026-01"),
            UploadAsync(db, companyId, uploaderId, expectedCashSourceId, csv, "STATEMENT-2026-01"));
        Assert.Single(concurrentUploads.OfType<OkObjectResult>());
        Assert.Single(concurrentUploads.Where(x => x is not OkObjectResult));

        Guid batchId;
        Guid transactionId;
        Guid workflowId;
        await using (var read = db.NewContext(companyId))
        {
            var batch = await read.ExternalCashbookImportBatches.SingleAsync(x =>
                x.StatementReference == "STATEMENT-2026-01");
            var row = await read.ExternalCashbookImportedTransactions.SingleAsync(x =>
                x.ImportBatchId == batch.Id);
            batchId = batch.Id;
            transactionId = row.Id;
            Assert.Equal(expectedCashSourceId, batch.ExpectedCashSourceId);
            Assert.Equal(ExternalCashbookImportStatus.PendingIndependentReview, batch.Status);
            Assert.Equal(uploaderId, batch.UploadedBy);
            Assert.Equal(csv, batch.OriginalBytes);
            Assert.Equal(csv.LongLength, batch.ByteLength);
            Assert.Equal(expectedHash, batch.Sha256);
            Assert.Equal(1, batch.TransactionCount);
            Assert.Equal("TX-UPLOAD-001", row.ExternalTransactionId);
            Assert.Equal(10m, row.Credit);
            Assert.Equal(ExternalCashbookTransactionStatus.Imported, row.Status);
            Assert.Null(batch.ReviewWorkflowId);
        }

        var batchMutation = await Assert.ThrowsAsync<PostgresException>(() =>
            db.ExecuteDatabaseAsync($"""
                UPDATE public."ExternalCashbookImportBatches"
                SET "OriginalBytes" = decode('00', 'hex')
                WHERE "Id" = '{batchId}';
                """));
        Assert.Contains("immutable", batchMutation.MessageText, StringComparison.OrdinalIgnoreCase);

        var rowMutation = await Assert.ThrowsAsync<PostgresException>(() =>
            db.ExecuteDatabaseAsync($"""
                UPDATE public."ExternalCashbookImportedTransactions"
                SET "Credit" = 11
                WHERE "Id" = '{transactionId}';
                """));
        Assert.Contains("immutable", rowMutation.MessageText, StringComparison.OrdinalIgnoreCase);

        await using (var uploaderDb = db.NewContext(companyId, uploaderId))
        {
            var uploader = Controller(uploaderDb, companyId, uploaderId);
            Assert.IsType<OkObjectResult>(await uploader.SubmitReview(batchId, CancellationToken.None));
            Assert.IsType<BadRequestObjectResult>(await uploader.SubmitReview(batchId, CancellationToken.None));
            Assert.IsType<BadRequestObjectResult>(await uploader.Authenticate(
                batchId, new ReviewExternalCashbookRequest("UPLOADER-CANNOT-AUTHENTICATE"), CancellationToken.None));
        }

        await using (var read = db.NewContext(companyId))
        {
            var batch = await read.ExternalCashbookImportBatches.SingleAsync(x => x.Id == batchId);
            workflowId = batch.ReviewWorkflowId ?? throw new InvalidOperationException("Review workflow was not created.");
        }

        await using (var prematureReviewerDb = db.NewContext(companyId, importReviewerId))
        {
            var premature = await Controller(prematureReviewerDb, companyId, importReviewerId)
                .Authenticate(batchId,
                    new ReviewExternalCashbookRequest("INDEPENDENT-SOURCE-CONFIRMATION-001"),
                    CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(premature);
        }

        await using (var approvalDb = db.NewContext(companyId, importReviewerId))
        {
            var approvalService = new ApprovalChainService(approvalDb);
            var workflow = await approvalService.DecideAsync(
                companyId, workflowId, importReviewerId, true,
                "Independently reviewed against the registered source-owner evidence.",
                CancellationToken.None);
            Assert.Equal(WorkflowStatus.Approved, workflow.Status);
        }

        await using (var reviewerDb = db.NewContext(companyId, importReviewerId))
        {
            var authenticated = await Controller(reviewerDb, companyId, importReviewerId)
                .Authenticate(batchId,
                    new ReviewExternalCashbookRequest("INDEPENDENT-SOURCE-CONFIRMATION-001"),
                    CancellationToken.None);
            Assert.IsType<OkObjectResult>(authenticated);
        }

        await using (var finalRead = db.NewContext(companyId))
        {
            var batch = await finalRead.ExternalCashbookImportBatches.SingleAsync(x => x.Id == batchId);
            var row = await finalRead.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == transactionId);
            Assert.Equal(ExternalCashbookImportStatus.Authenticated, batch.Status);
            Assert.Equal(importReviewerId, batch.IndependentlyReviewedBy);
            Assert.Equal("INDEPENDENT-SOURCE-CONFIRMATION-001", batch.IndependentEvidenceReference);
            Assert.Equal(csv, batch.OriginalBytes);
            Assert.Equal(expectedHash, batch.Sha256);
            Assert.Equal(ExternalCashbookTransactionStatus.Imported, row.Status);
            Assert.Empty(await finalRead.PublicSectorBudgetExecutionActuals
                .Where(x => x.CompanyId == companyId).ToListAsync());
        }

        var duplicate = await UploadAsync(
            db, companyId, uploaderId, expectedCashSourceId, csv, "STATEMENT-2026-01");
        Assert.IsType<BadRequestObjectResult>(duplicate);

        var wrongSourceIdentity = await UploadAsync(
            db, companyId, uploaderId, expectedCashSourceId, csv, "STATEMENT-WRONG-SOURCE", "OTHER-ERP");
        Assert.IsType<BadRequestObjectResult>(wrongSourceIdentity);

        var nextPeriodEnd = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var gapCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-GAP-001,2026-02-15T00:00:00Z,,EXT-GAP-001,Gap period receipt,0,10,USD,CASH-01,false,");
        var periodGap = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            gapCsv, "STATEMENT-PERIOD-GAP",
            periodStart: PeriodEnd.AddDays(1), periodEnd: nextPeriodEnd,
            openingBalance: 110m, closingBalance: 120m, totalCredits: 10m);
        Assert.IsType<BadRequestObjectResult>(periodGap);

        var wrongOpening = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            gapCsv, "STATEMENT-OPENING-MISMATCH",
            periodStart: PeriodEnd, periodEnd: nextPeriodEnd,
            openingBalance: 109m, closingBalance: 119m, totalCredits: 10m);
        Assert.IsType<BadRequestObjectResult>(wrongOpening);

        var overlappingPeriod = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            gapCsv, "STATEMENT-PERIOD-OVERLAP",
            periodStart: PeriodStart.AddDays(15), periodEnd: nextPeriodEnd,
            openingBalance: 110m, closingBalance: 120m, totalCredits: 10m);
        Assert.IsType<BadRequestObjectResult>(overlappingPeriod);

        var duplicateAcrossPeriodsCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\\n" +
            "TX-UPLOAD-001,2026-02-15T00:00:00Z,,EXT-REF-001,Duplicate external identity,0,10,USD,CASH-01,false,");
        var duplicateAcrossPeriods = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            duplicateAcrossPeriodsCsv, "STATEMENT-DUPLICATE-TRANSACTION",
            periodStart: PeriodEnd, periodEnd: nextPeriodEnd,
            openingBalance: 110m, closingBalance: 120m, totalCredits: 10m);
        Assert.IsType<BadRequestObjectResult>(duplicateAcrossPeriods);

        var partialReversalCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-UPLOAD-REV-PARTIAL,2026-02-15T00:00:00Z,,EXT-REV-PARTIAL,Partial reversal,5,0,USD,CASH-01,true,TX-UPLOAD-001");
        var partialReversal = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            partialReversalCsv, "STATEMENT-PARTIAL-REVERSAL",
            periodStart: PeriodEnd, periodEnd: nextPeriodEnd,
            openingBalance: 110m, closingBalance: 105m, totalDebits: 5m, totalCredits: 0m);
        Assert.IsType<BadRequestObjectResult>(partialReversal);

        var fullReversalCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-UPLOAD-REV-001,2026-02-15T00:00:00Z,,EXT-REV-001,Full reversal,10,0,USD,CASH-01,true,TX-UPLOAD-001");
        var fullReversal = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            fullReversalCsv, "STATEMENT-FULL-REVERSAL",
            periodStart: PeriodEnd, periodEnd: nextPeriodEnd,
            openingBalance: 110m, closingBalance: 100m, totalDebits: 10m, totalCredits: 0m);
        Assert.IsType<OkObjectResult>(fullReversal);

        var thirdPeriodEnd = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
        var duplicateReversalCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-UPLOAD-REV-002,2026-03-15T00:00:00Z,,EXT-REV-002,Duplicate reversal,10,0,USD,CASH-01,true,TX-UPLOAD-001");
        var duplicateReversal = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            duplicateReversalCsv, "STATEMENT-DUPLICATE-REVERSAL",
            periodStart: nextPeriodEnd, periodEnd: thirdPeriodEnd,
            openingBalance: 100m, closingBalance: 90m, totalDebits: 10m, totalCredits: 0m);
        Assert.IsType<BadRequestObjectResult>(duplicateReversal);

        var reversalOfReversalCsv = Encoding.UTF8.GetBytes(
            "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId\n" +
            "TX-UPLOAD-REV-003,2026-03-15T00:00:00Z,,EXT-REV-003,Reversal of reversal,0,10,USD,CASH-01,true,TX-UPLOAD-REV-001");
        var reversalOfReversal = await UploadAsync(db, companyId, uploaderId, expectedCashSourceId,
            reversalOfReversalCsv, "STATEMENT-REVERSAL-OF-REVERSAL",
            periodStart: nextPeriodEnd, periodEnd: thirdPeriodEnd,
            openingBalance: 100m, closingBalance: 110m, totalCredits: 10m, totalDebits: 0m);
        Assert.IsType<BadRequestObjectResult>(reversalOfReversal);

        await using var finalHistory = db.NewContext(companyId);
        var acceptedBatches = await finalHistory.ExternalCashbookImportBatches
            .OrderBy(x => x.PeriodStart).ToListAsync();
        Assert.Equal(2, acceptedBatches.Count);
        Assert.Equal(2, await finalHistory.ExternalCashbookImportedTransactions.CountAsync());
        var acceptedReversal = await finalHistory.ExternalCashbookImportedTransactions
            .SingleAsync(x => x.IsReversal);
        Assert.Equal("TX-UPLOAD-001", acceptedReversal.OriginalTransactionId);
        Assert.Equal(10m, acceptedReversal.Debit);
        Assert.Equal(0m, acceptedReversal.Credit);
    }
}
