using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class SupplierFinanceProviderReferenceUniquenessIntegrationTests
{
    [PostgresFact]
    public async Task Provider_payment_references_are_case_insensitively_unique_per_company_and_liability()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        const string indexName = "UX_SupplierFinanceProviderPayments_Company_Liability_Ref_CI";

        // Isolate the unique-index contract from the separate liability/company trigger contract.
        await db.ExecuteDatabaseAsync("""
            ALTER TABLE public."SupplierFinanceProviderPayments"
            DISABLE TRIGGER trg_supplier_finance_provider_payment_company;
            """);
        try
        {
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW());
                """);

            var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ExecuteDatabaseAsync($"""
                    INSERT INTO public."SupplierFinanceProviderPayments"
                        ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                         "ProviderReference", "CreatedAt")
                    VALUES
                        ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                         '2026-12-31T00:00:00Z', 'pay-abc', NOW());
                    """));

            Assert.Equal("23505", duplicate.SqlState);
            Assert.Equal(indexName, duplicate.ConstraintName);

            // The uniqueness scope remains company + liability, not a global provider-reference namespace.
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{Guid.NewGuid()}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW()),
                    ('{Guid.NewGuid()}', '{Guid.NewGuid()}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW());
                """);
        }
        finally
        {
            await db.ExecuteDatabaseAsync("""
                ALTER TABLE public."SupplierFinanceProviderPayments"
                ENABLE TRIGGER trg_supplier_finance_provider_payment_company;
                """);
        }
    }


    [PostgresFact]
    public async Task Migration_fails_closed_when_legacy_case_only_provider_reference_duplicates_exist()
    {
        await using var db = await TestDb.CreateAsync("20261231200000_AddFixedAssetAvailableForUseDate");
        var companyId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();

        await db.ExecuteDatabaseAsync("""
            ALTER TABLE public."SupplierFinanceProviderPayments"
            DISABLE TRIGGER trg_supplier_finance_provider_payment_company;
            """);
        try
        {
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SupplierFinanceProviderPayments"
                    ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                     "ProviderReference", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'PAY-ABC', NOW()),
                    ('{Guid.NewGuid()}', '{companyId}', '{liabilityId}', 10,
                     '2026-12-31T00:00:00Z', 'pay-abc', NOW());
                """);
        }
        finally
        {
            await db.ExecuteDatabaseAsync("""
                ALTER TABLE public."SupplierFinanceProviderPayments"
                ENABLE TRIGGER trg_supplier_finance_provider_payment_company;
                """);
        }

        await using var context = db.NewContext(null);
        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        var migrationFailure = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync());

        Assert.Equal("P0001", migrationFailure.SqlState);
        Assert.Contains("existing case-only duplicates must be reconciled", migrationFailure.Message,
            StringComparison.OrdinalIgnoreCase);

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM public."__EFMigrationsHistory"
                 WHERE "MigrationId" = '20261231210000_EnforceCaseInsensitiveSupplierFinanceProviderReference'),
                (SELECT COUNT(*) FROM pg_indexes
                 WHERE schemaname = 'public'
                   AND indexname = 'IX_SupplierFinanceProviderPayments_CompanyId_SupplierFinanceLia'),
                (SELECT COUNT(*) FROM pg_indexes
                 WHERE schemaname = 'public'
                   AND indexname = 'UX_SupplierFinanceProviderPayments_Company_Liability_Ref_CI');
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(0L, reader.GetInt64(0));
        Assert.Equal(1L, reader.GetInt64(1));
        Assert.Equal(0L, reader.GetInt64(2));
    }


    [PostgresFact]
    public async Task Concurrent_case_only_provider_reference_collision_returns_conflict_and_keeps_one_payment()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var arrangementId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var dueDate = invoiceDate.AddDays(30);

        await using (var seed = db.NewContext(companyId, userId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Supplier finance concurrent reference",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SF-RACE-001",
                Name = "Supplier finance race supplier", Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = ApexERP.Domain.Common.PeriodStatus.Open
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AP-SF-RACE-JRN-001", EntryDate = invoiceDate,
                Source = ApexERP.Domain.Common.JournalSource.AP, Reference = "AP-SF-RACE-001",
                Status = ApexERP.Domain.Common.JournalStatus.Posted
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = invoiceId, CompanyId = companyId, InvoiceNo = "AP-SF-RACE-001",
                SupplierId = supplierId, InvoiceDate = invoiceDate, DueDate = dueDate,
                Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                Outstanding = 100m, WhtAmount = 0m, Status = InvoiceStatus.Posted,
                JournalEntryId = journalId
            });
            seed.SupplierFinanceArrangements.Add(new SupplierFinanceArrangement
            {
                Id = arrangementId, CompanyId = companyId, ArrangementReference = "SF-RACE-001",
                FinanceProviderName = "Provider", TermsAndConditions = "Test terms",
                EffectiveFrom = invoiceDate.AddDays(-1), IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        // A posted invoice with even a draft direct reversal sibling is not a valid
        // source for a new supplier-finance liability link.
        await using (var linkContext = db.NewContext(companyId, userId))
        {
            var linkController = new ApController(linkContext, null!, null!, null!, null!, null!, null!)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("company_id", companyId.ToString()),
                            new Claim("sub", userId.ToString())
                        }, "integration-test"))
                    }
                }
            };
            var linkResult = await linkController.LinkSupplierFinanceLiability(
                arrangementId,
                new LinkSupplierFinanceLiabilityRequest(
                    invoiceId, invoiceDate.AddDays(45), "Trade and other payables"),
                CancellationToken.None);
            Assert.IsType<ConflictObjectResult>(linkResult);
            Assert.Empty(await linkContext.SupplierFinanceLiabilities
                .Where(x => x.CompanyId == companyId && x.ApInvoiceId == invoiceId).ToListAsync());
        }

        await using (var seedLiability = db.NewContext(companyId, userId))
        {
            seedLiability.SupplierFinanceLiabilities.Add(new SupplierFinanceLiability
            {
                Id = liabilityId, CompanyId = companyId, ArrangementId = arrangementId,
                ApInvoiceId = invoiceId, EntityPaymentDueDate = dueDate,
                StatementOfFinancialPositionLineItem = "Trade and other payables"
            });
            await seedLiability.SaveChangesAsync();
        }

        var interceptor = new ConcurrentProviderPaymentInsertInterceptor(
            db.ConnectionString, companyId, liabilityId, invoiceDate.AddDays(5));
        var options = new DbContextOptionsBuilder<ApexErpDbContext>()
            .UseNpgsql(db.ConnectionString)
            .AddInterceptors(interceptor)
            .Options;
        await using var actionContext = new ApexErpDbContext(options)
        {
            CurrentCompanyId = companyId,
            CurrentUserId = userId
        };
        var controller = new ApController(actionContext, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", userId.ToString())
                    }, "integration-test"))
                }
            }
        };

        var missingEvidence = await controller.RecordSupplierFinanceProviderPayment(
            liabilityId, new RecordSupplierFinanceProviderPaymentRequest(
                25m, invoiceDate.AddDays(5), "pay-abc"), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(missingEvidence);
        Assert.False(interceptor.Inserted);

        var concurrentOverpayment = await controller.RecordSupplierFinanceProviderPayment(
            liabilityId, new RecordSupplierFinanceProviderPaymentRequest(
                80m, invoiceDate.AddDays(5), "pay-def", "PROVIDER-STATEMENT-002"), CancellationToken.None);

        // A separate database writer inserts 25 while the controller has already checked the
        // cumulative amount. The database liability-row lock must reject the now-over-ceiling
        // 25 + 80 settlement, and the API must translate that guard into a client conflict.
        Assert.IsType<BadRequestObjectResult>(concurrentOverpayment);
        Assert.True(interceptor.Inserted);

        var duplicateReference = await controller.RecordSupplierFinanceProviderPayment(
            liabilityId, new RecordSupplierFinanceProviderPaymentRequest(
                25m, invoiceDate.AddDays(5), "pay-abc", "PROVIDER-STATEMENT-001"), CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(duplicateReference);

        // Simulate subsequent direct AP settlements reducing the remaining supplier-payable
        // balance below the provider amount already recorded. Further provider payments must
        // use the residual AP balance, not the invoice's original gross payable.
        await using var residualContext = db.NewContext(companyId, userId);
        var invoiceAfterDirectSettlement = await residualContext.ApInvoices.SingleAsync(x => x.Id == invoiceId);
        invoiceAfterDirectSettlement.Outstanding = 20m;
        await residualContext.SaveChangesAsync();
        var residualController = new ApController(residualContext, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", userId.ToString())
                    }, "integration-test"))
                }
            }
        };
        var exceedsResidual = await residualController.RecordSupplierFinanceProviderPayment(
            liabilityId, new RecordSupplierFinanceProviderPaymentRequest(
                1m, invoiceDate.AddDays(6), "PAY-AFTER-DIRECT-SETTLEMENT", "PROVIDER-STATEMENT-003"),
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(exceedsResidual);

        await using var verify = db.NewContext(companyId, userId);
        var payments = await verify.SupplierFinanceProviderPayments
            .Where(x => x.CompanyId == companyId && x.SupplierFinanceLiabilityId == liabilityId)
            .ToListAsync();
        Assert.Single(payments);
        Assert.Equal("PAY-ABC", payments[0].ProviderReference);
    }

    [PostgresFact]
    public async Task Provider_payment_is_rejected_when_a_direct_ap_reversal_sibling_is_still_draft()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var arrangementId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var originalJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(companyId, userId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Supplier finance reversed source",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SF-REV-001",
                Name = "Supplier finance reversal supplier", Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = ApexERP.Domain.Common.PeriodStatus.Open
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = originalJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-SF-REV-ORIGINAL", EntryDate = invoiceDate,
                    Source = ApexERP.Domain.Common.JournalSource.AP, Reference = "AP-SF-REV-001",
                    Status = ApexERP.Domain.Common.JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = reversalJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-SF-REV-REVERSAL", EntryDate = invoiceDate.AddDays(2),
                    Source = ApexERP.Domain.Common.JournalSource.AP, Reference = "AP-SF-REV-001",
                    Status = ApexERP.Domain.Common.JournalStatus.Draft,
                    ReversalOfId = originalJournalId
                });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = invoiceId, CompanyId = companyId, InvoiceNo = "AP-SF-REV-001",
                SupplierId = supplierId, InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                Currency = "USD", ExchangeRate = 1m, Subtotal = 100m, Total = 100m,
                Outstanding = 100m, WhtAmount = 0m, Status = InvoiceStatus.Posted,
                JournalEntryId = originalJournalId
            });
            seed.SupplierFinanceArrangements.Add(new SupplierFinanceArrangement
            {
                Id = arrangementId, CompanyId = companyId, ArrangementReference = "SF-REV-001",
                FinanceProviderName = "Provider", TermsAndConditions = "Test terms",
                EffectiveFrom = invoiceDate.AddDays(-1), IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using (var seedLiability = db.NewContext(companyId, userId))
        {
            seedLiability.SupplierFinanceLiabilities.Add(new SupplierFinanceLiability
            {
                Id = liabilityId, CompanyId = companyId, ArrangementId = arrangementId,
                ApInvoiceId = invoiceId, EntityPaymentDueDate = invoiceDate.AddDays(45),
                StatementOfFinancialPositionLineItem = "Trade and other payables"
            });
            await seedLiability.SaveChangesAsync();
            seedLiability.SupplierFinanceProviderPayments.Add(new SupplierFinanceProviderPayment
            {
                Id = Guid.NewGuid(), CompanyId = companyId, SupplierFinanceLiabilityId = liabilityId,
                Amount = 25m, PaymentDate = invoiceDate.AddDays(1),
                ProviderReference = "PAY-REV-001", EvidenceReference = "PROVIDER-STATEMENT-REV-001"
            });
            await seedLiability.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId);
        var apService = new ApService(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        var reversalError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            apService.ReverseInvoiceAsync(companyId, invoiceId, invoiceDate.AddDays(3),
                "Supplier-finance liability must be unwound first", userId));
        Assert.Contains("supplier-finance liability linkage", reversalError.Message,
            StringComparison.OrdinalIgnoreCase);

        var controller = new ApController(context, null!, null!, null!, null!, null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString()),
                        new Claim("sub", userId.ToString())
                    }, "integration-test"))
                }
            }
        };

        var result = await controller.RecordSupplierFinanceProviderPayment(
            liabilityId, new RecordSupplierFinanceProviderPaymentRequest(
                25m, invoiceDate.AddDays(5), "PAY-AFTER-REVERSAL", "PROVIDER-STATEMENT-002"), CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        await using var verify = db.NewContext(companyId, userId);
        var preservedProviderPayments = await verify.SupplierFinanceProviderPayments
            .Where(x => x.CompanyId == companyId && x.SupplierFinanceLiabilityId == liabilityId)
            .ToListAsync();
        Assert.Single(preservedProviderPayments);
        Assert.Equal("PAY-REV-001", preservedProviderPayments[0].ProviderReference);
    }

    private sealed class ConcurrentProviderPaymentInsertInterceptor(
        string connectionString, Guid companyId, Guid liabilityId, DateTime paymentDate) : SaveChangesInterceptor
    {
        private int _inserted;
        public bool Inserted => Volatile.Read(ref _inserted) == 1;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _inserted, 1, 0) == 0)
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO public."SupplierFinanceProviderPayments"
                        ("Id", "CompanyId", "SupplierFinanceLiabilityId", "Amount", "PaymentDate",
                         "ProviderReference", "CreatedAt")
                    VALUES (@id, @companyId, @liabilityId, 25, @paymentDate, 'PAY-ABC', NOW());
                    """;
                command.Parameters.AddWithValue("id", Guid.NewGuid());
                command.Parameters.AddWithValue("companyId", companyId);
                command.Parameters.AddWithValue("liabilityId", liabilityId);
                command.Parameters.AddWithValue("paymentDate", paymentDate);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }
}
