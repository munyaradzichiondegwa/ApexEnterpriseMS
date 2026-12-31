using ApexERP.Application.Services;
using Microsoft.EntityFrameworkCore;
using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class FxRevaluationCarryingValueIntegrationTests
{
    [PostgresFact]
    public async Task Subsequent_revaluation_uses_prior_posted_adjustments_and_nets_their_reversals()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var monetaryAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var sourceJournalId = Guid.NewGuid();
        var priorRevaluationId = Guid.NewGuid();
        var asOfDate = new DateTime(2026, 12, 29);

        await using (var seed = db.NewContext(companyId, tenantId: tenantId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "FX carrying value integration tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "FX carrying value integration company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = companyId,
                Year = 2026,
                PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = monetaryAccountId, CompanyId = companyId, Code = "1300",
                    Name = "EUR monetary receivable", Type = GlAccountType.Asset,
                    Currency = "EUR", IsActive = true, IsPostable = true, IsMonetary = true
                },
                new GlAccount
                {
                    Id = offsetAccountId, CompanyId = companyId, Code = "4100",
                    Name = "FX gain and source offset", Type = GlAccountType.Income,
                    Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId,
                FromCurrency = "EUR",
                ToCurrency = "USD",
                RateDate = asOfDate,
                Rate = 1.30m,
                RateSource = "Integration test closing rate",
                SourceReference = "FX-CARRY-2026-12-29"
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = sourceJournalId, CompanyId = companyId, EntryNo = "FX-CARRY-SOURCE",
                    EntryDate = new DateTime(2026, 12, 1), PeriodId = periodId,
                    Source = JournalSource.Manual, Reference = "EUR-RECEIVABLE-001",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new()
                        {
                            GlAccountId = monetaryAccountId, Debit = 100m, Currency = "EUR",
                            ExchangeRate = 1m, BaseDebit = 100m
                        },
                        new()
                        {
                            GlAccountId = offsetAccountId, Credit = 100m, Currency = "EUR",
                            ExchangeRate = 1m, BaseCredit = 100m
                        }
                    }
                },
                new JournalEntry
                {
                    Id = priorRevaluationId, CompanyId = companyId, EntryNo = "FX-CARRY-PRIOR",
                    EntryDate = new DateTime(2026, 12, 15), PeriodId = periodId,
                    Source = JournalSource.FxRevaluation, Reference = "FX-REVAL-20261215",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new()
                        {
                            GlAccountId = monetaryAccountId, Debit = 20m, Currency = "USD",
                            ExchangeRate = 1m, BaseDebit = 20m
                        },
                        new()
                        {
                            GlAccountId = offsetAccountId, Credit = 20m, Currency = "USD",
                            ExchangeRate = 1m, BaseCredit = 20m
                        }
                    }
                });
            await seed.SaveChangesAsync();
        }

        // Unapproved rates must not drive a statutory closing-rate remeasurement.
        await using (var unapprovedContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FxRevaluationService(unapprovedContext,
                new GlPostingService(unapprovedContext, new AuditService(unapprovedContext), new JournalControlOptions()));
            var unapprovedPreview = await service.PreviewAsync(companyId, asOfDate);
            Assert.Contains("EUR", unapprovedPreview.MissingRates);
            Assert.Empty(unapprovedPreview.Lines);
        }

        await using (var approveContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var rate = await approveContext.ExchangeRates.SingleAsync(x =>
                x.CompanyId == companyId && x.FromCurrency == "EUR" && x.ToCurrency == "USD");
            rate.ApprovedBy = Guid.NewGuid();
            rate.ApprovedAt = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
            await approveContext.SaveChangesAsync();
        }

        await using (var previewContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FxRevaluationService(previewContext,
                new GlPostingService(previewContext, new AuditService(previewContext), new JournalControlOptions()));
            var preview = await service.PreviewAsync(companyId, asOfDate);

            var line = Assert.Single(preview.Lines);
            Assert.Equal(100m, line.ForeignCurrencyBalance);
            Assert.Equal(120m, line.CurrentFunctionalBalance);
            Assert.Equal(130m, line.RevaluedFunctionalBalance);
            Assert.Equal(10m, line.Adjustment);
        }

        await using (var reversalContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(reversalContext,
                new AuditService(reversalContext), new JournalControlOptions());
            await gl.ReverseAsync(companyId, priorRevaluationId,
                new DateTime(2026, 12, 20), "Reverse prior FX revaluation for carrying-value regression");
        }

        await using (var afterReversalContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FxRevaluationService(afterReversalContext,
                new GlPostingService(afterReversalContext,
                    new AuditService(afterReversalContext), new JournalControlOptions()));
            var preview = await service.PreviewAsync(companyId, asOfDate);

            var line = Assert.Single(preview.Lines);
            Assert.Equal(100m, line.ForeignCurrencyBalance);
            Assert.Equal(100m, line.CurrentFunctionalBalance);
            Assert.Equal(130m, line.RevaluedFunctionalBalance);
            Assert.Equal(30m, line.Adjustment);
        }

        Guid reversalJournalId;
        await using (var verifyContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var original = await verifyContext.JournalEntries.SingleAsync(x => x.Id == priorRevaluationId);
            var reversal = await verifyContext.JournalEntries.SingleAsync(x => x.ReversalOfId == original.Id);
            reversalJournalId = reversal.Id;
        }

        await using (var tamperContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var reversalLine = await tamperContext.JournalLines.FirstAsync(x =>
                x.JournalEntryId == reversalJournalId);
            reversalLine.Debit += 1m;
            reversalLine.BaseDebit += 1m;
            var immutabilityError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => tamperContext.SaveChangesAsync());
            Assert.Contains("immutable", immutabilityError.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using (var verificationContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FxRevaluationService(verificationContext,
                new GlPostingService(verificationContext,
                    new AuditService(verificationContext), new JournalControlOptions()));
            var protectedPreview = await service.PreviewAsync(companyId, asOfDate);
            var protectedLine = Assert.Single(protectedPreview.Lines);
            Assert.Equal(30m, protectedLine.Adjustment);
        }
    }
}
