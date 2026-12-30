using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>
/// Exercises the real external-cashbook controller actions against disposable PostgreSQL.
/// HTTP/JWT middleware is covered separately; these tests cover controller transactions,
/// exact source matching, independence, audit evidence and database persistence.
/// </summary>
public sealed class ExternalCashbookImportLifecycleControllerIntegrationTests
{
    [PostgresFact]
    public async Task Authenticated_cashbook_rows_match_posted_bank_ar_ap_sources_and_support_independent_exclusion()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var uploaderId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        var matcherId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var clearingGlId = Guid.NewGuid();
        var arGlId = Guid.NewGuid();
        var apGlId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var bankTransactionId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var bankRowId = Guid.NewGuid();
        var arRowId = Guid.NewGuid();
        var apRowId = Guid.NewGuid();
        var excludedRowId = Guid.NewGuid();
        var duplicateBankRowId = Guid.NewGuid();
        var transactionDate = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var periodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        const string header = "ExternalTransactionId,TransactionDate,PostingDate,SourceDocumentReference,Description,Debit,Credit,Currency,ExternalAccountCode,ReversalIndicator,OriginalTransactionId";
        var bytes = Encoding.UTF8.GetBytes(header + "\n" +
            "BANK-1,2026-01-15T00:00:00Z,2026-01-15T00:00:00Z,BANK-REF-25,Bank movement,25,0,USD,CASH-01,false,\n" +
            "AR-1,2026-01-15T00:00:00Z,2026-01-15T00:00:00Z,AR-REF-50,Customer receipt,0,50,USD,CASH-01,false,\n" +
            "AP-1,2026-01-15T00:00:00Z,2026-01-15T00:00:00Z,AP-REF-20,Supplier payment,20,0,USD,CASH-01,false,\n" +
            "EXC-1,2026-01-15T00:00:00Z,2026-01-15T00:00:00Z,EXC-REF-5,Excluded source line,5,0,USD,CASH-01,false,\n" +
            "BANK-2,2026-01-15T00:00:00Z,2026-01-15T00:00:00Z,BANK-REF-25,Duplicate bank movement,25,0,USD,CASH-01,false,");
        var parsed = ExternalCashbookCsvParser.Parse(bytes, "USD", periodStart, periodEnd,
            75m, 50m, 100m, 75m, 5, true);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "External cashbook lifecycle test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId, CompanyId = companyId, Name = "Cashbook lifecycle role",
                PermissionsJson = "[]", IsSystemRole = false
            });
            seed.Users.AddRange(
                TestUser(uploaderId, companyId, roleId, "uploader"),
                TestUser(reviewerId, companyId, roleId, "reviewer"),
                TestUser(matcherId, companyId, roleId, "matcher"));
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating bank",
                    Type = GlAccountType.Asset, SubType = "BANK", Currency = "USD",
                    CashFlowCategory = CashFlowCategory.CashAndCashEquivalents, IsActive = true, IsBankAccount = true
                },
                new GlAccount
                {
                    Id = clearingGlId, CompanyId = companyId, Code = "2990", Name = "Cashbook clearing",
                    Type = GlAccountType.Liability, SubType = "CLEARING", Currency = "USD",
                    IsActive = true
                },
                new GlAccount
                {
                    Id = arGlId, CompanyId = companyId, Code = "1100", Name = "Receivables control",
                    Type = GlAccountType.Asset, SubType = "AR_CONTROL", Currency = "USD",
                    IsActive = true, IsControlAccount = true
                },
                new GlAccount
                {
                    Id = apGlId, CompanyId = companyId, Code = "2100", Name = "Payables control",
                    Type = GlAccountType.Liability, SubType = "AP_CONTROL", Currency = "USD",
                    IsActive = true, IsControlAccount = true
                });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating account",
                AccountNo = "BANK-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlId, CurrentBalance = 100m
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "C-001", Name = "Test customer",
                Currency = "USD", IsActive = true
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "S-001", Name = "Test supplier",
                Currency = "USD", IsActive = true
            });
            seed.WorkflowRequests.Add(new WorkflowRequest
            {
                Id = workflowId, CompanyId = companyId, RequestType = "ExternalCashbookImportBatch",
                ReferenceId = batchId, ReferenceTable = nameof(ExternalCashbookImportBatch),
                SubmittedBy = uploaderId, Amount = 125m, Status = WorkflowStatus.Approved,
                CreatedBy = uploaderId
            });
            seed.WorkflowApprovals.Add(new WorkflowApproval
            {
                CompanyId = companyId, WorkflowRequestId = workflowId, Tier = 1,
                ApproverId = reviewerId, Approved = true,
                Comments = "Independent source authentication", DecidedAt = DateTime.UtcNow,
                CreatedBy = reviewerId
            });
            seed.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
            {
                Id = batchId, CompanyId = companyId, SourceSystemCode = "IFMIS",
                SourceSystemName = "IFMIS", SourceLedgerIdentifier = "LEDGER-01",
                SourceAccountCode = "CASH-01", StatementReference = "IFMIS-2026-01",
                Currency = "USD", CreditsIncreaseBalance = true,
                PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = 100m, ClosingBalance = 75m,
                TotalDebits = 75m, TotalCredits = 50m, TransactionCount = 5,
                OriginalFileName = "ifmis-2026-01.csv", MediaType = "text/csv",
                ParserVersion = "apex-ipsas24-cashbook-v1",
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                ByteLength = bytes.LongLength, OriginalBytes = bytes,
                UploadedBy = uploaderId, UploadedAt = DateTime.UtcNow,
                ReviewWorkflowId = workflowId, IndependentEvidenceReference = "TREASURY-REVIEW-001",
                IndependentlyReviewedBy = reviewerId, IndependentlyReviewedAt = DateTime.UtcNow,
                Status = ExternalCashbookImportStatus.Authenticated, CreatedBy = uploaderId
            });
            var ids = new[] { bankRowId, arRowId, apRowId, excludedRowId, duplicateBankRowId };
            seed.ExternalCashbookImportedTransactions.AddRange(parsed.Transactions.Select((row, index) =>
                new ExternalCashbookImportedTransaction
                {
                    Id = ids[index], CompanyId = companyId, ImportBatchId = batchId,
                    ExternalTransactionId = row.ExternalTransactionId,
                    TransactionDate = row.TransactionDate, PostingDate = row.PostingDate,
                    SourceDocumentReference = row.SourceDocumentReference, Description = row.Description,
                    Debit = row.Debit, Credit = row.Credit, Currency = row.Currency,
                    ExternalAccountCode = row.ExternalAccountCode, IsReversal = row.IsReversal,
                    OriginalTransactionId = row.OriginalTransactionId,
                    SourceLineNumber = row.SourceLineNumber,
                    TransactionFingerprint = row.TransactionFingerprint,
                    Status = ExternalCashbookTransactionStatus.Imported, CreatedBy = uploaderId
                }));
            await seed.SaveChangesAsync();
        }

        Guid bankJournalId;
        Guid arJournalId;
        Guid apJournalId;
        await using (var posting = db.NewContext(companyId, matcherId))
        {
            var gl = Gl(posting);
            bankJournalId = (await gl.PostAsync(companyId, transactionDate, JournalSource.Manual,
                "Cashbook bank source match", "BANK-REF-25",
                new[] { Cr(bankGlId, 25m), Dr(clearingGlId, 25m) }, default, matcherId)).Id;
            arJournalId = (await gl.PostAsync(companyId, transactionDate, JournalSource.AR,
                "Cashbook AR receipt source match", "RCPT-001",
                new[] { Dr(bankGlId, 50m), Cr(arGlId, 50m) }, default, matcherId)).Id;
            apJournalId = (await gl.PostAsync(companyId, transactionDate, JournalSource.AP,
                "Cashbook AP payment source match", "PAY-001",
                new[] { Dr(apGlId, 20m), Cr(bankGlId, 20m) }, default, matcherId)).Id;

            posting.BankTransactions.Add(new BankTransaction
            {
                Id = bankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = transactionDate, Description = "Bank cashbook match",
                Debit = 25m, Credit = 0m, Reference = "BANK-REF-25",
                IsReconciled = false, JournalEntryId = bankJournalId
            });
            posting.ArReceipts.Add(new ArReceipt
            {
                Id = receiptId, CompanyId = companyId, ReceiptNo = "RCPT-001",
                CustomerId = customerId, ReceiptDate = transactionDate, Currency = "USD",
                Amount = 50m, Reference = "AR-REF-50", JournalEntryId = arJournalId
            });
            posting.ApPayments.Add(new ApPayment
            {
                Id = paymentId, CompanyId = companyId, PaymentNo = "PAY-001",
                SupplierId = supplierId, PaymentDate = transactionDate, Currency = "USD",
                Amount = 20m, BankReference = "AP-REF-20", JournalEntryId = apJournalId
            });
            await posting.SaveChangesAsync();
        }

        // The uploader and independent reviewer cannot perform the subsequent matching/exclusion.
        foreach (var actorId in new[] { uploaderId, reviewerId })
        {
            await using var context = db.NewContext(companyId, actorId);
            var denied = await Controller(context, companyId, actorId).ExcludeTransaction(batchId, excludedRowId,
                new ExcludeExternalCashbookTransactionRequest("Reason", "EVIDENCE-001"), default);
            Assert.IsType<BadRequestObjectResult>(denied);
        }

        async Task<IActionResult> MatchBankAsync(Guid rowId)
        {
            await using var context = db.NewContext(companyId, matcherId);
            return await Controller(context, companyId, matcherId).MatchBankTransaction(
                batchId, rowId, new MatchExternalCashbookBankTransactionRequest(bankTransactionId), default);
        }

        var bankResults = await Task.WhenAll(
            MatchBankAsync(bankRowId),
            MatchBankAsync(duplicateBankRowId));
        Assert.Single(bankResults.OfType<OkObjectResult>());
        Assert.Single(bankResults.OfType<BadRequestObjectResult>());
        // Both requests race for the same posted bank transaction. The winner is intentionally
        // nondeterministic; assert that exactly the winning row is linked and the loser remains
        // imported rather than assuming scheduler order.
        var winningBankResult = Assert.IsType<OkObjectResult>(bankResults.Single(x => x is OkObjectResult));
        var matchedBankRowId = (Guid)winningBankResult.Value!.GetType().GetProperty("Id")!
            .GetValue(winningBankResult.Value)!;
        Assert.Contains(matchedBankRowId, new[] { bankRowId, duplicateBankRowId });

        var losingBankRowId = matchedBankRowId == bankRowId ? duplicateBankRowId : bankRowId;
        await using (var bankStatementReconciliation = db.NewContext(companyId, matcherId))
        {
            var bankTransaction = await bankStatementReconciliation.BankTransactions
                .SingleAsync(x => x.Id == bankTransactionId);
            bankTransaction.IsReconciled = true;
            bankTransaction.MatchedStatementLineHash = Guid.NewGuid();
            await bankStatementReconciliation.SaveChangesAsync();
        }
        var doubleAllocated = await MatchBankAsync(losingBankRowId);
        Assert.IsType<BadRequestObjectResult>(doubleAllocated);

        // A Draft reversal sibling makes the still-Posted receipt journal ambiguous.
        await using (var addDraftArReversal = db.NewContext(companyId, matcherId))
        {
            var original = await addDraftArReversal.JournalEntries.SingleAsync(x => x.Id == arJournalId);
            addDraftArReversal.JournalEntries.Add(new JournalEntry
            {
                CompanyId = companyId, PeriodId = original.PeriodId,
                EntryNo = "AR-DRAFT-REV", EntryDate = transactionDate,
                Source = JournalSource.AR, Reference = original.Reference,
                Status = JournalStatus.Draft, ReversalOfId = original.Id
            });
            await addDraftArReversal.SaveChangesAsync();
        }
        IActionResult arBlocked;
        await using (var context = db.NewContext(companyId, matcherId))
            arBlocked = await Controller(context, companyId, matcherId).MatchArReceipt(
                batchId, arRowId, new MatchExternalCashbookSourceRequest(receiptId), default);
        Assert.IsType<BadRequestObjectResult>(arBlocked);
        await using (var removeDraftArReversal = db.NewContext(companyId, matcherId))
        {
            var draft = await removeDraftArReversal.JournalEntries.SingleAsync(x => x.EntryNo == "AR-DRAFT-REV");
            removeDraftArReversal.JournalEntries.Remove(draft);
            await removeDraftArReversal.SaveChangesAsync();
        }

        IActionResult arMatch;
        await using (var context = db.NewContext(companyId, matcherId))
            arMatch = await Controller(context, companyId, matcherId).MatchArReceipt(
                batchId, arRowId, new MatchExternalCashbookSourceRequest(receiptId), default);
        Assert.IsType<OkObjectResult>(arMatch);

        // Apply the same lifecycle rule to AP payment source journals.
        await using (var addDraftApReversal = db.NewContext(companyId, matcherId))
        {
            var original = await addDraftApReversal.JournalEntries.SingleAsync(x => x.Id == apJournalId);
            addDraftApReversal.JournalEntries.Add(new JournalEntry
            {
                CompanyId = companyId, PeriodId = original.PeriodId,
                EntryNo = "AP-DRAFT-REV", EntryDate = transactionDate,
                Source = JournalSource.AP, Reference = original.Reference,
                Status = JournalStatus.Draft, ReversalOfId = original.Id
            });
            await addDraftApReversal.SaveChangesAsync();
        }
        IActionResult apBlocked;
        await using (var context = db.NewContext(companyId, matcherId))
            apBlocked = await Controller(context, companyId, matcherId).MatchApPayment(
                batchId, apRowId, new MatchExternalCashbookSourceRequest(paymentId), default);
        Assert.IsType<BadRequestObjectResult>(apBlocked);
        await using (var removeDraftApReversal = db.NewContext(companyId, matcherId))
        {
            var draft = await removeDraftApReversal.JournalEntries.SingleAsync(x => x.EntryNo == "AP-DRAFT-REV");
            removeDraftApReversal.JournalEntries.Remove(draft);
            await removeDraftApReversal.SaveChangesAsync();
        }

        IActionResult apMatch;
        await using (var context = db.NewContext(companyId, matcherId))
            apMatch = await Controller(context, companyId, matcherId).MatchApPayment(
                batchId, apRowId, new MatchExternalCashbookSourceRequest(paymentId), default);
        Assert.IsType<OkObjectResult>(apMatch);

        IActionResult exclusion;
        await using (var context = db.NewContext(companyId, matcherId))
        {
            exclusion = await Controller(context, companyId, matcherId).ExcludeTransaction(batchId, excludedRowId,
                new ExcludeExternalCashbookTransactionRequest(
                    "Duplicate source line retained as evidence but excluded from reconciliation.",
                    "TREASURY-EXCLUSION-001"), default);
        }
        Assert.IsType<OkObjectResult>(exclusion);

        await using var verify = db.NewContext(companyId);
        var bankRow = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == bankRowId);
        var duplicateBankRow = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == duplicateBankRowId);
        var arRow = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == arRowId);
        var apRow = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == apRowId);
        var excludedRow = await verify.ExternalCashbookImportedTransactions.SingleAsync(x => x.Id == excludedRowId);

        var winningRow = matchedBankRowId == bankRowId ? bankRow : duplicateBankRow;
        var losingRow = matchedBankRowId == bankRowId ? duplicateBankRow : bankRow;
        Assert.Equal(ExternalCashbookTransactionStatus.MatchedToBank, winningRow.Status);
        Assert.Equal(bankTransactionId, winningRow.MatchedBankTransactionId);
        Assert.Equal(ExternalCashbookTransactionStatus.Imported, losingRow.Status);
        Assert.Equal(ExternalCashbookTransactionStatus.MatchedToArReceipt, arRow.Status);
        Assert.Equal(receiptId, arRow.MatchedArReceiptId);
        Assert.Equal(ExternalCashbookTransactionStatus.MatchedToApPayment, apRow.Status);
        Assert.Equal(paymentId, apRow.MatchedApPaymentId);
        Assert.Equal(ExternalCashbookTransactionStatus.Excluded, excludedRow.Status);
        Assert.Equal(matcherId, excludedRow.ExcludedBy);
        Assert.False(await verify.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
            x.CompanyId == companyId && x.SourceRecordId != Guid.Empty &&
            new[] { bankRowId, arRowId, apRowId, excludedRowId, duplicateBankRowId }.Contains(x.SourceRecordId)));
        Assert.True(await verify.AuditLogs.AnyAsync(x => x.EntityId == excludedRowId));
    }

    private static ExternalCashbookImportController Controller(
        ApexErpDbContext db, Guid companyId, Guid userId)
    {
        var controller = new ExternalCashbookImportController(
            db, new ApprovalChainService(db), new AuditService(db));
        var identity = new ClaimsIdentity(new[]
        {
            new Claim("sub", userId.ToString("D")),
            new Claim("company_id", companyId.ToString("D")),
            new Claim("permissions", "PublicSectorBudgetOverride"),
            new Claim("permissions", "WorkflowDecide")
        }, "integration-test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private static User TestUser(Guid id, Guid companyId, Guid roleId, string suffix) => new()
    {
        Id = id, CompanyId = companyId, RoleId = roleId,
        Email = $"cashbook-lifecycle.{suffix}@example.test", PasswordHash = "test-only",
        FirstName = "Cashbook", LastName = suffix, IsActive = true
    };

    private static GlPostingService Gl(ApexErpDbContext db) =>
        new(db, new AuditService(db), new JournalControlOptions { AllowSelfApproval = false });

    private static GlLineRequest Dr(Guid accountId, decimal amount) =>
        new(accountId, amount, 0m, "USD", 1m, null, "External cashbook lifecycle test");

    private static GlLineRequest Cr(Guid accountId, decimal amount) =>
        new(accountId, 0m, amount, "USD", 1m, null, "External cashbook lifecycle test");
}
