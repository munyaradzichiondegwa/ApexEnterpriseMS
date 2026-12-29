using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class BankStatementImportIntegrationTests
{
    [PostgresFact]
    public async Task Bank_statement_source_bytes_and_transactions_are_tenant_scoped_and_immutable()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var uploader = Guid.NewGuid();
        var authenticator = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var transactionId = Guid.NewGuid();
        var originalBytes = Encoding.UTF8.GetBytes("ExternalTransactionId,TransactionDate,Description,Reference,Debit,Credit,Currency\nTX-001,2026-12-15T10:00:00Z,Test,REF-001,10,0,USD");
        var digest = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant();
        var periodStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var sourceBytes = new byte[] { 1, 2, 3 };
        var sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();

        await using (var seed = db.NewContext(companyId, uploader))
        {
            seed.Companies.AddRange(
                new Company { Id = companyId, Name = "Bank Evidence Test", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, Name = "Other Bank Tenant", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            var bankGl = new GlAccount
            {
                CompanyId = companyId, Code = "MC-BANK-001", Name = "Statement Bank",
                Type = GlAccountType.Asset, IsActive = true, IsBankAccount = true
            };
            var account = new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating USD",
                AccountNo = "ACC-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGl.Id
            };
            var batch = new BankStatementImportBatch
            {
                Id = batchId, CompanyId = companyId, BankAccountId = bankAccountId,
                SourceInstitution = "Test Bank", SourceAccountReference = "ACC-001",
                StatementReference = "STMT-2026-12", PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = 100m, ClosingBalance = 90m, TotalDebits = 10m, TotalCredits = 0m,
                TransactionCount = 1, OriginalFileName = "statement.csv", MediaType = "text/csv",
                ParserVersion = "apex-bank-csv-v1", Sha256 = digest,
                ByteLength = originalBytes.Length, OriginalBytes = originalBytes,
                UploadedBy = uploader, UploadedAt = periodStart,
                AuthenticationMethod = BankStatementOriginAuthenticationMethod.UnverifiedUpload,
                Status = BankStatementImportStatus.PendingAuthentication
            };
            var imported = new BankStatementImportedTransaction
            {
                Id = transactionId, CompanyId = companyId, ImportBatchId = batchId,
                BankAccountId = bankAccountId, ExternalTransactionId = "TX-001",
                TransactionDate = periodStart.AddDays(14).AddHours(10), Description = "Test",
                Reference = "REF-001", Debit = 10m, Credit = 0m, Currency = "USD",
                SourceLineNumber = 2, TransactionFingerprint = new string('a', 64),
                Status = BankStatementImportedTransactionStatus.Imported
            };
            seed.GlAccounts.Add(bankGl);
            seed.BankAccounts.Add(account);
            seed.BankStatementImportBatches.Add(batch);
            seed.BankStatementImportedTransactions.Add(imported);
            await seed.SaveChangesAsync();
        }

        await using (var otherTenant = db.NewContext(otherCompanyId))
        {
            Assert.Empty(await otherTenant.BankStatementImportBatches.ToListAsync());
            Assert.Empty(await otherTenant.BankStatementImportedTransactions.ToListAsync());
        }

        await using (var authentication = db.NewContext(companyId, authenticator))
        {
            var batch = await authentication.BankStatementImportBatches.SingleAsync(x => x.Id == batchId);
            batch.AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation;
            batch.AuthenticationEvidenceReference = "BANK-CONFIRM-001";
            batch.AuthenticatedBy = authenticator;
            batch.AuthenticatedAt = periodStart.AddDays(20);
            batch.Status = BankStatementImportStatus.Authenticated;
            await authentication.SaveChangesAsync();
        }

        await using (var immutableFile = db.NewContext(companyId))
        {
            var batch = await immutableFile.BankStatementImportBatches.SingleAsync(x => x.Id == batchId);
            batch.OriginalBytes = Encoding.UTF8.GetBytes("tampered");
            await Assert.ThrowsAsync<InvalidOperationException>(() => immutableFile.SaveChangesAsync());
        }

        await using (var immutableTransaction = db.NewContext(companyId))
        {
            var imported = await immutableTransaction.BankStatementImportedTransactions.SingleAsync(x => x.Id == transactionId);
            imported.Debit = 999m;
            await Assert.ThrowsAsync<InvalidOperationException>(() => immutableTransaction.SaveChangesAsync());
        }

        await using (var verify = db.NewContext(companyId))
        {
            var batch = await verify.BankStatementImportBatches.SingleAsync(x => x.Id == batchId);
            var imported = await verify.BankStatementImportedTransactions.SingleAsync(x => x.Id == transactionId);
            Assert.Equal(digest, batch.Sha256);
            Assert.Equal(originalBytes, batch.OriginalBytes);
            Assert.Equal(BankStatementImportStatus.Authenticated, batch.Status);
            Assert.Equal(10m, imported.Debit);
            Assert.Equal(BankStatementImportedTransactionStatus.Imported, imported.Status);
        }
    }

    [PostgresFact]
    public async Task Statement_matching_requires_the_exact_posted_movement_on_the_registered_bank_GL_account()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var uploader = Guid.NewGuid();
        var authenticator = Guid.NewGuid();
        var matcher = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();
        var offsetExpenseAccountId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var wrongImportedId = Guid.NewGuid();
        var validImportedId = Guid.NewGuid();
        var wrongBankTransactionId = Guid.NewGuid();
        var validBankTransactionId = Guid.NewGuid();
        var wrongJournalId = Guid.NewGuid();
        var validJournalId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var periodStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var sourceBytes = Encoding.UTF8.GetBytes("statement-evidence");
        var sourceHash = Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Bank statement journal evidence company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                    Name = "Registered bank GL", Type = GlAccountType.Asset,
                    Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true
                },
                new GlAccount
                {
                    Id = otherAccountId, CompanyId = companyId, Code = "1010",
                    Name = "Unrelated asset", Type = GlAccountType.Asset,
                    Currency = "USD", IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = offsetExpenseAccountId, CompanyId = companyId, Code = "6000",
                    Name = "Unrelated expense", Type = GlAccountType.Expense,
                    Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
                AccountNo = "BANK-EXACT-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlAccountId
            });
            seed.BankStatementImportBatches.Add(new BankStatementImportBatch
            {
                Id = batchId, CompanyId = companyId, BankAccountId = bankAccountId,
                SourceInstitution = "Test Bank", SourceAccountReference = "BANK-EXACT-001",
                StatementReference = "STMT-EXACT-001", PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = 0m, ClosingBalance = -30m, TotalDebits = 30m, TotalCredits = 0m,
                TransactionCount = 2, OriginalFileName = "statement.csv", MediaType = "text/csv",
                ParserVersion = "apex-bank-csv-v1", Sha256 = sourceHash,
                ByteLength = sourceBytes.Length, OriginalBytes = sourceBytes,
                UploadedBy = uploader, UploadedAt = periodStart,
                AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation,
                AuthenticationEvidenceReference = "BANK-CONFIRM-EXACT-001",
                AuthenticatedBy = authenticator, AuthenticatedAt = periodStart.AddDays(1),
                Status = BankStatementImportStatus.Authenticated
            });
            seed.BankStatementImportedTransactions.AddRange(
                new BankStatementImportedTransaction
                {
                    Id = wrongImportedId, CompanyId = companyId, ImportBatchId = batchId,
                    BankAccountId = bankAccountId, ExternalTransactionId = "WRONG-001",
                    TransactionDate = date, Description = "Wrong journal account",
                    Reference = "REF-WRONG", Debit = 10m, Credit = 0m, Currency = "USD",
                    SourceLineNumber = 2, TransactionFingerprint = new string('c', 64),
                    Status = BankStatementImportedTransactionStatus.Imported
                },
                new BankStatementImportedTransaction
                {
                    Id = validImportedId, CompanyId = companyId, ImportBatchId = batchId,
                    BankAccountId = bankAccountId, ExternalTransactionId = "VALID-001",
                    TransactionDate = date, Description = "Correct bank GL journal",
                    Reference = "REF-VALID", Debit = 20m, Credit = 0m, Currency = "USD",
                    SourceLineNumber = 3, TransactionFingerprint = new string('d', 64),
                    Status = BankStatementImportedTransactionStatus.Imported
                });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = wrongJournalId, CompanyId = companyId, EntryNo = "BANK-WRONG-JE",
                    EntryDate = date, Source = JournalSource.Manual, Reference = "WRONG-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = otherAccountId, Debit = 10m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 10m },
                        new() { GlAccountId = offsetExpenseAccountId, Credit = 10m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 10m }
                    }
                },
                new JournalEntry
                {
                    Id = validJournalId, CompanyId = companyId, EntryNo = "BANK-VALID-JE",
                    EntryDate = date, Source = JournalSource.Manual, Reference = "VALID-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = bankGlAccountId, Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m },
                        new() { GlAccountId = otherAccountId, Debit = 20m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m }
                    }
                });
            seed.BankTransactions.AddRange(
                new BankTransaction
                {
                    Id = wrongBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = date, Description = "Wrong journal account", Debit = 10m,
                    Reference = "REF-WRONG", JournalEntryId = wrongJournalId
                },
                new BankTransaction
                {
                    Id = validBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = date.AddHours(4), Description = "Correct bank GL journal", Debit = 20m,
                    Reference = "REF-VALID", JournalEntryId = validJournalId
                });
            var externalCashbookBatchId = Guid.NewGuid();
            seed.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
            {
                Id = externalCashbookBatchId, CompanyId = companyId,
                SourceSystemCode = "IFMIS", SourceSystemName = "IFMIS",
                SourceLedgerIdentifier = "LEDGER-01", SourceAccountCode = "CASH-01",
                StatementReference = "IFMIS-EXACT-001", Currency = "USD",
                CreditsIncreaseBalance = true, PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = 0m, ClosingBalance = -10m, TotalDebits = 10m,
                TotalCredits = 0m, TransactionCount = 1, OriginalFileName = "ifmis.csv",
                MediaType = "text/csv", ParserVersion = "apex-ipsas24-cashbook-v1",
                Sha256 = new string('a', 64), ByteLength = 1, OriginalBytes = new byte[] { 1 },
                UploadedBy = uploader, UploadedAt = periodStart,
                ReviewWorkflowId = Guid.NewGuid(), IndependentEvidenceReference = "TREASURY-REVIEW-EXACT-001",
                IndependentlyReviewedBy = authenticator, IndependentlyReviewedAt = periodStart.AddDays(1),
                Status = ExternalCashbookImportStatus.Authenticated, CreatedBy = uploader
            });
            seed.ExternalCashbookImportedTransactions.Add(new ExternalCashbookImportedTransaction
            {
                Id = Guid.NewGuid(), CompanyId = companyId, ImportBatchId = externalCashbookBatchId,
                ExternalTransactionId = "IFMIS-ALLOCATED-001", TransactionDate = date,
                SourceDocumentReference = "REF-WRONG", Description = "Already allocated external cashbook row",
                Debit = 10m, Credit = 0m, Currency = "USD", ExternalAccountCode = "CASH-01",
                SourceLineNumber = 2, TransactionFingerprint = new string('b', 64),
                Status = ExternalCashbookTransactionStatus.MatchedToBank,
                MatchedBankTransactionId = wrongBankTransactionId, MatchedBy = matcher,
                MatchedAt = date, CreatedBy = uploader
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, matcher);
        var controller = new BankStatementImportController(
            context, null!, new AuditService(context), null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", matcher.ToString())
                }, "integration-test"))
            }
        };

        var rejected = await controller.MatchTransaction(batchId, wrongImportedId,
            new MatchBankStatementTransactionRequest(wrongBankTransactionId), CancellationToken.None);
        var rejectedResult = Assert.IsType<BadRequestObjectResult>(rejected);
        var rejectionMessage = rejectedResult.Value!.GetType().GetProperty("error")!
            .GetValue(rejectedResult.Value)!.ToString();
        Assert.Contains("external cashbook", rejectionMessage!, StringComparison.OrdinalIgnoreCase);
        var matched = await controller.MatchTransaction(batchId, validImportedId,
            new MatchBankStatementTransactionRequest(validBankTransactionId), CancellationToken.None);
        Assert.IsType<OkObjectResult>(matched);

        var persisted = await context.BankStatementImportedTransactions.SingleAsync(x => x.Id == validImportedId);
        Assert.Equal(BankStatementImportedTransactionStatus.Matched, persisted.Status);
        Assert.Equal(validBankTransactionId, persisted.MatchedBankTransactionId);
        Assert.False(await context.BankStatementImportedTransactions.AnyAsync(x =>
            x.Id == wrongImportedId && x.Status == BankStatementImportedTransactionStatus.Matched));
    }

    [PostgresFact]
    public async Task Statement_completeness_allows_posted_cashbook_payments_still_outstanding_at_the_bank()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var uploader = Guid.NewGuid();
        var authenticator = Guid.NewGuid();
        var matcher = Guid.NewGuid();
        var certifier = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var importedLineId = Guid.NewGuid();
        var matchedBankTransactionId = Guid.NewGuid();
        var outstandingBankTransactionId = Guid.NewGuid();
        var matchedJournalId = Guid.NewGuid();
        var outstandingJournalId = Guid.NewGuid();
        var matchedDate = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        var outstandingDate = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var periodStart = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var originalBytes = Encoding.UTF8.GetBytes("statement-source");
        var digest = Convert.ToHexString(SHA256.HashData(originalBytes)).ToLowerInvariant();

        await using (var seed = db.NewContext(companyId, uploader))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Outstanding cashbook certification",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                    Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true, IsBankAccount = true
                },
                new GlAccount
                {
                    Id = offsetAccountId, CompanyId = companyId, Code = "6000",
                    Name = "Bank payment expense", Type = GlAccountType.Expense, Currency = "USD",
                    IsActive = true, IsPostable = true
                });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating USD",
                AccountNo = "BANK-OUTSTANDING-001", BankName = "Test Bank",
                Currency = "USD", GlAccountId = bankGlAccountId
            });
            seed.BankStatementImportBatches.Add(new BankStatementImportBatch
            {
                Id = batchId, CompanyId = companyId, BankAccountId = bankAccountId,
                SourceInstitution = "Test Bank", SourceAccountReference = "BANK-OUTSTANDING-001",
                StatementReference = "STMT-OUTSTANDING-001", PeriodStart = periodStart, PeriodEnd = periodEnd,
                OpeningBalance = 100m, ClosingBalance = 90m, TotalDebits = 10m, TotalCredits = 0m,
                TransactionCount = 1, OriginalFileName = "statement.csv", MediaType = "text/csv",
                ParserVersion = "apex-bank-csv-v1", Sha256 = digest,
                ByteLength = originalBytes.Length, OriginalBytes = originalBytes,
                UploadedBy = uploader, UploadedAt = periodStart,
                AuthenticationMethod = BankStatementOriginAuthenticationMethod.IndependentBankConfirmation,
                AuthenticationEvidenceReference = "BANK-CONFIRM-OUTSTANDING-001",
                AuthenticatedBy = authenticator, AuthenticatedAt = periodStart.AddDays(1),
                Status = BankStatementImportStatus.Authenticated
            });
            seed.BankStatementImportedTransactions.Add(new BankStatementImportedTransaction
            {
                Id = importedLineId, CompanyId = companyId, ImportBatchId = batchId,
                BankAccountId = bankAccountId, ExternalTransactionId = "STATEMENT-RECEIPT-001",
                TransactionDate = matchedDate, Description = "Statement bank debit",
                Reference = "STATEMENT-REF-001", Debit = 10m, Credit = 0m, Currency = "USD",
                SourceLineNumber = 2, TransactionFingerprint = new string('e', 64),
                Status = BankStatementImportedTransactionStatus.Matched,
                MatchedBankTransactionId = matchedBankTransactionId,
                MatchedBy = matcher, MatchedAt = periodStart.AddDays(2)
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = matchedJournalId, CompanyId = companyId, EntryNo = "BANK-MATCHED-001",
                    EntryDate = matchedDate, Source = JournalSource.Manual, Reference = "STATEMENT-REF-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = bankGlAccountId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = offsetAccountId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m }
                    }
                },
                new JournalEntry
                {
                    Id = outstandingJournalId, CompanyId = companyId, EntryNo = "BANK-OUTSTANDING-001",
                    EntryDate = outstandingDate, Source = JournalSource.Manual, Reference = "OUTSTANDING-PAYMENT-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = bankGlAccountId, Credit = 5m, BaseCredit = 5m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = offsetAccountId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m }
                    }
                });
            seed.BankTransactions.AddRange(
                new BankTransaction
                {
                    Id = matchedBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = matchedDate, Description = "Matched statement debit",
                    Debit = 10m, Reference = "STATEMENT-REF-001", JournalEntryId = matchedJournalId,
                    IsReconciled = true, MatchedStatementLineHash = importedLineId
                },
                new BankTransaction
                {
                    Id = outstandingBankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                    TransactionDate = outstandingDate, Description = "Posted payment not yet on bank statement",
                    Debit = 5m, Reference = "OUTSTANDING-PAYMENT-001", JournalEntryId = outstandingJournalId,
                    IsReconciled = false
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, certifier);
        var controller = new BankStatementImportController(
            context, null!, new AuditService(context), null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", certifier.ToString())
                }, "integration-test"))
            }
        };

        var result = await controller.CertifyCompleteness(batchId, CancellationToken.None);
        Assert.IsType<OkObjectResult>(result);
        var certified = await context.BankStatementImportBatches.SingleAsync(x => x.Id == batchId);
        Assert.Equal(BankStatementImportStatus.Certified, certified.Status);
    }

}
