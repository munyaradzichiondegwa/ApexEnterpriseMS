using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests
{
    public sealed class ApThreeWayMatchIntegrationTests
    {
        private sealed record Fixture(Guid CompanyId, Guid SupplierId, Guid VendorId,
            Guid InventoryItemId, Guid ExpenseAccountId, Guid ApControlAccountId,
            Guid VatAccountId, Guid WhtAccountId, Guid PurchaseOrderId,
            Guid FirstPoLineId, Guid SecondPoLineId);

        private static async Task<Fixture> SeedAsync(TestDb db, bool duplicateItemLines)
        {
            var companyId = Guid.NewGuid();
            var supplierId = Guid.NewGuid();
            var vendorId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            var assetId = Guid.NewGuid();
            var cogsId = Guid.NewGuid();
            var apId = Guid.NewGuid();
            var vatId = Guid.NewGuid();
            var whtId = Guid.NewGuid();
            var poId = Guid.NewGuid();
            var firstLineId = Guid.NewGuid();
            var secondLineId = Guid.NewGuid();

            await using var ctx = db.NewContext(companyId);
            ctx.Companies.Add(new Company
            {
                Id = companyId, Name = "AP Match Test Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            ctx.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "MATCH-SUP",
                Name = "Match Supplier", Currency = "USD", IsActive = true,
                WhtApplicable = false, PaymentTermsDays = 30,
                ProcurementVendorId = vendorId, ProcurementVendorLinkedAtUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
                ProcurementVendorLinkedBy = Guid.NewGuid(),
                ProcurementVendorLinkReason = "Seeded fixture confirms both records are the same legal counterparty.",
                ProcurementVendorLinkEvidenceReference = "TEST-KYC-MATCH-001"
            });
            ctx.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "MATCH-VEN",
                Name = "Match Vendor", Currency = "USD", IsApproved = true
            });
            ctx.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsId, CompanyId = companyId, Code = "5100", Name = "COGS", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = apId, CompanyId = companyId, Code = "2100", Name = "AP Control", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatId, CompanyId = companyId, Code = "1400", Name = "VAT Input", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = whtId, CompanyId = companyId, Code = "2200", Name = "WHT Payable", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            ctx.TaxAccountMappings.Add(new TaxAccountMapping
            {
                CompanyId = companyId, TaxType = TaxType.WHT, Purpose = "AP-WHT-PAYABLE",
                GlAccountId = whtId, VersionNumber = 1, EffectiveFrom = new DateTime(2026, 1, 1),
                Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(),
                SubmittedAt = new DateTime(2026, 1, 1), ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1)
            });
            ctx.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "MATCH-ITEM",
                Name = "Matched inventory item", UnitOfMeasure = "EA",
                AssetAccountId = assetId, CogsAccountId = cogsId,
                IsActive = true, ValuationMethod = ValuationMethod.FIFO
            });
            ctx.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId, CompanyId = companyId, VendorId = vendorId,
                PoNo = "PO-MATCH-001", IssueDate = new DateTime(2026, 12, 1),
                Status = PurchaseOrderStatus.Approved, Currency = "USD", Total = duplicateItemLines ? 60m : 20m,
                Lines = duplicateItemLines
                    ? new List<PurchaseOrderLine>
                    {
                        new() { Id = firstLineId, InventoryItemId = itemId, QuantityOrdered = 2m, QuantityReceived = 2m, UnitCost = 10m, LineTotal = 20m },
                        new() { Id = secondLineId, InventoryItemId = itemId, QuantityOrdered = 2m, QuantityReceived = 2m, UnitCost = 20m, LineTotal = 40m }
                    }
                    : new List<PurchaseOrderLine>
                    {
                        new() { Id = firstLineId, InventoryItemId = itemId, QuantityOrdered = 2m, QuantityReceived = 2m, UnitCost = 10m, LineTotal = 20m }
                    }
            });
            await ctx.SaveChangesAsync();
            return new Fixture(companyId, supplierId, vendorId, itemId, expenseId, apId,
                vatId, whtId, poId, firstLineId, secondLineId);
        }

        private static (ApService Ap, ApMatchService Match) Services(ApexErpDbContext ctx)
        {
            var audit = new AuditService(ctx);
            var settings = new SettingsService(ctx);
            var governance = new GovernanceService(ctx, audit, settings);
            var match = new ApMatchService(ctx, settings, audit, governance);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            return (new ApService(ctx, gl, match), match);
        }

        [PostgresFact]
        public async Task AP_capture_rejects_missing_invoice_date_before_creating_a_document()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            await using var ctx = db.NewContext(f.CompanyId);
            var (ap, _) = Services(ctx);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId, default, "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Invoice", 1m, 10m, null, f.ExpenseAccountId) }));
            Assert.Contains("date", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await ctx.ApInvoices.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
        }

        [PostgresFact]
        public async Task AP_match_rejects_changed_contract_currency_and_supplier_identity()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            await using var ctx = db.NewContext(f.CompanyId);
            var (ap, match) = Services(ctx);
            var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                new DateTime(2026, 12, 20), "USD", 1m,
                new[] { new ApInvoiceLineRequest("PO line", 1m, 10m, null, f.ExpenseAccountId,
                    f.InventoryItemId, PurchaseOrderLineId: f.FirstPoLineId) },
                purchaseOrderId: f.PurchaseOrderId);

            var po = await ctx.PurchaseOrders.SingleAsync(x => x.Id == f.PurchaseOrderId);
            // Purchase-order currency is immutable once recorded. Verify the database
            // rejects a contractual currency mutation, then reload the authoritative PO
            // before testing the independent supplier/vendor crosswalk control.
            po.Currency = "EUR";
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
            await ctx.Entry(po).ReloadAsync();
            Assert.Equal("USD", po.Currency);
            var currencyMatch = await match.EvaluateAsync(f.CompanyId, invoice);
            Assert.Equal(MatchOutcome.Matched, currencyMatch.Outcome);

            var supplier = await ctx.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
            supplier.ProcurementVendorId = null;
            await ctx.SaveChangesAsync();
            var supplierError = await Assert.ThrowsAsync<InvalidOperationException>(() => match.EvaluateAsync(f.CompanyId, invoice));
            Assert.Contains("supplier", supplierError.Message, StringComparison.OrdinalIgnoreCase);
        }

        [PostgresFact]
        public async Task AP_match_does_not_average_away_price_variances_between_duplicate_item_PO_lines_and_posting_persists_block()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: true);
            await using var ctx = db.NewContext(f.CompanyId);
            var (ap, match) = Services(ctx);

            var correctlyAttributedInvoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                new DateTime(2026, 12, 19), "USD", 1m,
                new[]
                {
                    new ApInvoiceLineRequest("First PO line", 1m, 10m, null, f.ExpenseAccountId,
                        f.InventoryItemId, PurchaseOrderLineId: f.FirstPoLineId),
                    new ApInvoiceLineRequest("Second PO line", 1m, 20m, null, f.ExpenseAccountId,
                        f.InventoryItemId, PurchaseOrderLineId: f.SecondPoLineId)
                }, purchaseOrderId: f.PurchaseOrderId);
            var correctlyMatched = await match.EvaluateAsync(f.CompanyId, correctlyAttributedInvoice);
            Assert.Equal(MatchOutcome.Matched, correctlyMatched.Outcome);

            // The aggregate average invoice price is $15, exactly the aggregate PO average.
            // Each invoice line is nevertheless priced against the wrong individual PO line.
            var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                new DateTime(2026, 12, 20), "USD", 1m,
                new[]
                {
                    new ApInvoiceLineRequest("First PO line", 1m, 20m, null, f.ExpenseAccountId,
                        f.InventoryItemId, PurchaseOrderLineId: f.FirstPoLineId),
                    new ApInvoiceLineRequest("Second PO line", 1m, 10m, null, f.ExpenseAccountId,
                        f.InventoryItemId, PurchaseOrderLineId: f.SecondPoLineId)
                }, purchaseOrderId: f.PurchaseOrderId);

            var result = await match.EvaluateAsync(f.CompanyId, invoice);
            Assert.Equal(MatchOutcome.Discrepancy, result.Outcome);
            Assert.Equal(2, result.Issues.Count);
            Assert.Contains(result.Issues, x => x.Message.Contains("20", StringComparison.Ordinal) && x.Message.Contains("10", StringComparison.Ordinal));
            Assert.Contains(result.Issues, x => x.Message.Contains("10", StringComparison.Ordinal) && x.Message.Contains("20", StringComparison.Ordinal));

            var returned = await ap.PostInvoiceAsync(f.CompanyId, invoice.Id,
                f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
            Assert.Equal(InvoiceStatus.Draft, returned.Status);
            Assert.Equal("Discrepancy", returned.MatchStatus);
            Assert.False(string.IsNullOrWhiteSpace(returned.MatchNotes));
            Assert.Empty(await ctx.JournalEntries.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
        }

        [PostgresFact]
        public async Task AP_match_override_serializes_competing_reviewers_and_is_invalidated_when_PO_evidence_changes()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            Guid invoiceId;

            await using (var ctx = db.NewContext(f.CompanyId))
            {
                var (ap, match) = Services(ctx);
                var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 20), "USD", 1m,
                    new[]
                    {
                        new ApInvoiceLineRequest("Price variance", 1m, 15m, null, f.ExpenseAccountId,
                            f.InventoryItemId, PurchaseOrderLineId: f.FirstPoLineId)
                    }, purchaseOrderId: f.PurchaseOrderId);
                invoiceId = invoice.Id;
                var result = await match.EvaluateAndStoreAsync(f.CompanyId, invoice);
                Assert.Equal(MatchOutcome.Discrepancy, result.Outcome);
                var preparer = Guid.NewGuid();
                invoice.CreatedBy = preparer;
                await ctx.SaveChangesAsync();

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    match.OverrideAsync(f.CompanyId, invoiceId, preparer, "Self-approval must be blocked."));
            }

            var approverOne = Guid.NewGuid();
            var approverTwo = Guid.NewGuid();
            async Task<bool> TryOverride(Guid approver)
            {
                await using var reviewer = db.NewContext(f.CompanyId, approver);
                var audit = new AuditService(reviewer);
                var settings = new SettingsService(reviewer);
                var match = new ApMatchService(reviewer, settings, audit,
                    new GovernanceService(reviewer, audit, settings));
                try
                {
                    var updated = await match.OverrideAsync(f.CompanyId, invoiceId, approver, "Reviewed supplier quotation variance");
                    return updated.MatchStatus == "Overridden";
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }

            var outcomes = await Task.WhenAll(TryOverride(approverOne), TryOverride(approverTwo));
            Assert.Single(outcomes.Where(x => x));

            Guid winningApprover;
            await using (var verify = db.NewContext(f.CompanyId))
            {
                var invoice = await verify.ApInvoices.SingleAsync(x => x.Id == invoiceId);
                Assert.Equal("Overridden", invoice.MatchStatus);
                Assert.Contains(invoice.MatchOverriddenBy, new Guid?[] { approverOne, approverTwo });
                winningApprover = invoice.MatchOverriddenBy!.Value;
            }

            // An approval is bound to the discrepancy that was reviewed. A changed PO
            // price invalidates that approval and leaves the invoice unposted for re-review.
            await using (var change = db.NewContext(f.CompanyId))
            {
                var poLine = await change.PurchaseOrderLines.SingleAsync(x => x.Id == f.FirstPoLineId);
                poLine.UnitCost = 12m;
                poLine.LineTotal = poLine.QuantityOrdered * poLine.UnitCost;
                await change.SaveChangesAsync();
            }

            await using (var posting = db.NewContext(f.CompanyId))
            {
                var (ap, _) = Services(posting);
                var returned = await ap.PostInvoiceAsync(f.CompanyId, invoiceId,
                    f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
                Assert.Equal(InvoiceStatus.Draft, returned.Status);
                Assert.Equal("Discrepancy", returned.MatchStatus);
                Assert.Null(returned.MatchOverriddenBy);
                Assert.Contains("12", returned.MatchNotes);
                Assert.Empty(await posting.JournalEntries.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
            }
        }

        [PostgresFact]
        public async Task AP_posting_clears_GRNI_and_books_price_variance_per_exact_PO_line_not_item_average()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: true);
            Guid grniAccountId = Guid.NewGuid();
            Guid varianceAccountId = Guid.NewGuid();
            await using (var setup = db.NewContext(f.CompanyId))
            {
                setup.GlAccounts.AddRange(
                    new GlAccount { Id = grniAccountId, CompanyId = f.CompanyId, Code = "2190", Name = "GRNI", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                    new GlAccount { Id = varianceAccountId, CompanyId = f.CompanyId, Code = "5190", Name = "Purchase price variance", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
                setup.CompanySettings.AddRange(
                    new CompanySetting { CompanyId = f.CompanyId, Key = "inventory.accounting.grniAccountId", Value = grniAccountId.ToString() },
                    new CompanySetting { CompanyId = f.CompanyId, Key = "inventory.accounting.purchasePriceVarianceAccountId", Value = varianceAccountId.ToString() });
                if (!await setup.AccountingPeriods.AnyAsync(x => x.CompanyId == f.CompanyId && x.Year == 2026 && x.PeriodNo == 12))
                    setup.AccountingPeriods.Add(new AccountingPeriod
                    {
                        CompanyId = f.CompanyId, Year = 2026, PeriodNo = 12,
                        StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
                    });
                await setup.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(f.CompanyId);
            var (ap, _) = Services(ctx);
            var first = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                new DateTime(2026, 12, 20), "USD", 1m,
                new[] { new ApInvoiceLineRequest("First PO line", 2m, 10m, null, f.ExpenseAccountId,
                    f.InventoryItemId, PurchaseOrderLineId: f.FirstPoLineId) },
                purchaseOrderId: f.PurchaseOrderId);
            var postedFirst = await ap.PostInvoiceAsync(f.CompanyId, first.Id,
                f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
            Assert.Equal(InvoiceStatus.Posted, postedFirst.Status);

            var second = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                new DateTime(2026, 12, 21), "USD", 1m,
                new[] { new ApInvoiceLineRequest("Second PO line", 1m, 20m, null, f.ExpenseAccountId,
                    f.InventoryItemId, PurchaseOrderLineId: f.SecondPoLineId) },
                purchaseOrderId: f.PurchaseOrderId);
            var postedSecond = await ap.PostInvoiceAsync(f.CompanyId, second.Id,
                f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
            Assert.Equal(InvoiceStatus.Posted, postedSecond.Status);

            var journal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Id == postedSecond.JournalEntryId);
            Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == grniAccountId).Sum(x => x.Debit));
            Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == f.ApControlAccountId).Sum(x => x.Credit));
            Assert.Empty(journal.Lines.Where(x => x.GlAccountId == varianceAccountId));
        }

        [PostgresFact]
        public async Task Supplier_bank_change_serializes_competing_requests_and_decisions()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            var requester = Guid.NewGuid();
            var verifier = Guid.NewGuid();

            async Task<ApControlsService> Controls(ApexErpDbContext ctx)
            {
                var audit = new AuditService(ctx);
                var settings = new SettingsService(ctx);
                var gov = new GovernanceService(ctx, audit, settings);
                return new ApControlsService(ctx, Services(ctx).Ap, gov, settings, audit);
            }

            async Task<Guid?> Request(string account)
            {
                await using var ctx = db.NewContext(f.CompanyId);
                var controls = await Controls(ctx);
                try
                {
                    return (await controls.RequestBankChangeAsync(f.CompanyId, f.SupplierId,
                        "Test Bank", account, null, requester)).Id;
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("awaiting verification"))
                { return null; }
            }

            var requests = await Task.WhenAll(Request("111111"), Request("222222"));
            var changeId = Assert.Single(requests.Where(x => x.HasValue))!.Value;
            await using (var ctx = db.NewContext(f.CompanyId))
            {
                var controls = await Controls(ctx);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    controls.VerifyBankChangeAsync(f.CompanyId, changeId, requester, "self review", true));
                Assert.True((await ctx.Suppliers.SingleAsync(x => x.Id == f.SupplierId)).PaymentHold);
            }

            async Task<bool> Decide(bool approve)
            {
                await using var ctx = db.NewContext(f.CompanyId);
                var controls = await Controls(ctx);
                try
                {
                    await controls.VerifyBankChangeAsync(f.CompanyId, changeId, verifier, "Independent callback", approve);
                    return true;
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("already been decided"))
                { return false; }
            }

            var decisions = await Task.WhenAll(Decide(true), Decide(false));
            Assert.Single(decisions.Where(x => x));
            await using var verify = db.NewContext(f.CompanyId);
            var change = await verify.SupplierBankChanges.SingleAsync(x => x.Id == changeId);
            var supplier = await verify.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
            Assert.False(supplier.PaymentHold);
            Assert.Equal(verifier, change.VerifiedBy);
            if (change.Status == "Verified") Assert.Equal(change.NewBankAccountNo, supplier.BankAccountNo);
            else Assert.Equal("Rejected", change.Status);

            // A bank-change request must not clear an unrelated pre-existing hold.
            supplier.PaymentHold = true;
            await verify.SaveChangesAsync();
            var heldControls = await Controls(verify);
            var held = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                heldControls.RequestBankChangeAsync(f.CompanyId, f.SupplierId, "Other Bank", "333333", null, requester));
            Assert.Contains("already on payment hold", held.Message);
            await verify.Entry(supplier).ReloadAsync();
            Assert.True(supplier.PaymentHold);
        }

        [PostgresFact]
        public async Task AP_payment_rejects_invalid_currency_and_missing_payment_date_before_allocating()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            await using var ctx = db.NewContext(f.CompanyId);
            var (ap, _) = Services(ctx);
            var allocations = new Dictionary<Guid, decimal> { [Guid.NewGuid()] = 10m };

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.PayAndAllocateAsync(f.CompanyId, f.SupplierId, new DateTime(2026, 12, 20),
                    "US", 10m, PaymentMethod.BankTransfer, Guid.NewGuid(), f.ApControlAccountId, allocations));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ap.PayAndAllocateAsync(f.CompanyId, f.SupplierId, default,
                    "USD", 10m, PaymentMethod.BankTransfer, Guid.NewGuid(), f.ApControlAccountId, allocations));
            Assert.Empty(await ctx.ApPayments.ToListAsync());
            Assert.Empty(await ctx.JournalEntries.ToListAsync());
        }

        [PostgresFact]
        public async Task AP_settlement_rejects_an_invoice_whose_source_journal_is_reversed()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            Guid invoiceId;
            Guid journalId;
            decimal outstanding;
            await using (var ctx = db.NewContext(f.CompanyId))
            {
                ctx.AccountingPeriods.Add(new AccountingPeriod
                {
                    CompanyId = f.CompanyId, Year = 2026, PeriodNo = 12,
                    StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
                });
                await ctx.SaveChangesAsync();
                var (ap, _) = Services(ctx);
                var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 10), "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Consulting", 1m, 10m, null, f.ExpenseAccountId) });
                var posted = await ap.PostInvoiceAsync(f.CompanyId, invoice.Id,
                    f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
                Assert.Equal(InvoiceStatus.Posted, posted.Status);
                invoiceId = posted.Id;
                journalId = posted.JournalEntryId!.Value;
                outstanding = posted.Outstanding;
            }

            await using (var reversalContext = db.NewContext(f.CompanyId))
            {
                var gl = new GlPostingService(reversalContext,
                    new AuditService(reversalContext), new JournalControlOptions());
                await gl.ReverseAsync(f.CompanyId, journalId,
                    new DateTime(2026, 12, 20), "Reverse source invoice before attempted settlement");
            }

            await using var settlement = db.NewContext(f.CompanyId);
            var (apService, _) = Services(settlement);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                apService.PayAndAllocateAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 20), "USD", outstanding,
                    PaymentMethod.BankTransfer, Guid.NewGuid(), f.ApControlAccountId,
                    new Dictionary<Guid, decimal> { [invoiceId] = outstanding }));
            Assert.Contains("posted, unreversed source journal", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await settlement.ApPayments.ToListAsync());
        }

        [PostgresFact]
        public async Task AP_supplier_invoice_duplicate_identity_is_serialized_across_concurrent_requests()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            var invoiceDate = new DateTime(2026, 12, 20);

            async Task<(ApInvoice? Invoice, string? Error)> Create(string supplierInvoiceNo)
            {
                await using var context = db.NewContext(f.CompanyId);
                var (ap, _) = Services(context);
                try
                {
                    var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                        invoiceDate, "USD", 1m,
                        new[] { new ApInvoiceLineRequest("Consulting", 1m, 25m, null, f.ExpenseAccountId) },
                        supplierInvoiceNo: supplierInvoiceNo);
                    return (invoice, null);
                }
                catch (InvalidOperationException ex)
                {
                    return (null, ex.Message);
                }
            }

            // These identifiers normalize to the same supplier-document identity.
            var results = await Task.WhenAll(Create("SUP-001/2026"), Create("sup1/2026"));
            Assert.Single(results.Where(x => x.Invoice != null));
            var rejected = Assert.Single(results.Where(x => x.Error != null));
            Assert.Contains("already been captured", rejected.Error!, StringComparison.OrdinalIgnoreCase);

            await using var verify = db.NewContext(f.CompanyId);
            var persisted = await verify.ApInvoices.Where(x =>
                x.CompanyId == f.CompanyId && x.SupplierId == f.SupplierId &&
                x.SupplierInvoiceNo != null).ToListAsync();
            Assert.Single(persisted);
        }

        [PostgresFact]
        public async Task AP_invoice_numbers_are_unique_under_concurrent_creation_without_supplier_reference()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            var invoiceDate = new DateTime(2026, 12, 20);

            async Task<ApInvoice> Create(decimal unitCost)
            {
                await using var context = db.NewContext(f.CompanyId);
                var (ap, _) = Services(context);
                return await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    invoiceDate, "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Consulting", 1m, unitCost, null, f.ExpenseAccountId) });
            }

            var created = await Task.WhenAll(Create(30m), Create(31m));
            Assert.Equal(2, created.Select(x => x.InvoiceNo).Distinct(StringComparer.Ordinal).Count());

            await using var verify = db.NewContext(f.CompanyId);
            var persisted = await verify.ApInvoices.Where(x =>
                x.CompanyId == f.CompanyId && created.Select(y => y.Id).Contains(x.Id)).ToListAsync();
            Assert.Equal(2, persisted.Count);
        }

        [PostgresFact]
        public async Task AP_invoice_creation_serializes_same_supplier_amount_date_duplicates_with_different_invoice_numbers()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            var invoiceDate = new DateTime(2026, 12, 20);

            async Task<(ApInvoice? Invoice, string? Error)> Create(string supplierInvoiceNo, decimal unitCost)
            {
                await using var context = db.NewContext(f.CompanyId);
                var (ap, _) = Services(context);
                try
                {
                    var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId, invoiceDate, "USD", 1m,
                        new[] { new ApInvoiceLineRequest("Consulting", 1m, unitCost, null, f.ExpenseAccountId) },
                        supplierInvoiceNo: supplierInvoiceNo);
                    return (invoice, null);
                }
                catch (InvalidOperationException ex)
                {
                    return (null, ex.Message);
                }
            }

            // Numerically equal decimal values with different scales must share the same lock key.
            var results = await Task.WhenAll(Create("SUP-100", 45m), Create("SUP-101", 45.00m));
            Assert.Single(results.Where(x => x.Invoice != null));
            var rejected = Assert.Single(results.Where(x => x.Error != null));
            Assert.Contains("appears to duplicate", rejected.Error!, StringComparison.OrdinalIgnoreCase);

            await using var verify = db.NewContext(f.CompanyId);
            Assert.Single(await verify.ApInvoices.Where(x =>
                x.CompanyId == f.CompanyId && x.SupplierId == f.SupplierId).ToListAsync());
        }

        [PostgresFact]
        public async Task AP_posting_rechecks_supplier_activity_after_draft_capture()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            Guid invoiceId;

            await using (var capture = db.NewContext(f.CompanyId))
            {
                var (ap, _) = Services(capture);
                var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 20), "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Consulting", 1m, 25m, null, f.ExpenseAccountId) });
                invoiceId = invoice.Id;
            }

            await using (var deactivate = db.NewContext(f.CompanyId))
            {
                var supplier = await deactivate.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
                supplier.IsActive = false;
                await deactivate.SaveChangesAsync();
            }

            await using var posting = db.NewContext(f.CompanyId);
            var (postingService, _) = Services(posting);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                postingService.PostInvoiceAsync(f.CompanyId, invoiceId,
                    f.ApControlAccountId, f.VatAccountId, f.WhtAccountId));
            Assert.Contains("supplier is inactive", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await posting.JournalEntries.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
            Assert.Equal(InvoiceStatus.Draft,
                (await posting.ApInvoices.SingleAsync(x => x.Id == invoiceId)).Status);
        }

        [PostgresFact]
        public async Task AP_same_supplier_amount_and_date_in_different_currencies_are_not_duplicate_invoices()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);
            var invoiceDate = new DateTime(2026, 12, 20);

            async Task<ApInvoice> Create(string currency, string supplierInvoiceNo)
            {
                await using var context = db.NewContext(f.CompanyId);
                var (ap, _) = Services(context);
                return await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId, invoiceDate,
                    currency, 1m,
                    new[] { new ApInvoiceLineRequest("Consulting", 1m, 45m, null, f.ExpenseAccountId) },
                    supplierInvoiceNo: supplierInvoiceNo);
            }

            var usd = await Create("USD", "SUP-USD-100");
            var zwg = await Create("ZWG", "SUP-ZWG-100");
            Assert.NotEqual(usd.Id, zwg.Id);

            await using var verify = db.NewContext(f.CompanyId);
            var persisted = await verify.ApInvoices.Where(x =>
                x.CompanyId == f.CompanyId && x.SupplierId == f.SupplierId).ToListAsync();
            Assert.Equal(2, persisted.Count);
            Assert.Contains(persisted, x => x.Currency == "USD");
            Assert.Contains(persisted, x => x.Currency == "ZWG");
        }

        [PostgresFact]
        public async Task AP_invoice_capture_reads_supplier_only_after_company_configuration_lock_is_acquired()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);

            await using var blocker = db.NewContext(f.CompanyId);
            await using var held = await blocker.Database.BeginTransactionAsync();
            await blocker.AcquireCompanyAccountingConfigurationLockAsync(f.CompanyId);

            async Task<ApInvoice> Capture()
            {
                await using var context = db.NewContext(f.CompanyId);
                var (ap, _) = Services(context);
                return await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 20), "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Configuration race", 1m, 25m, null, f.ExpenseAccountId) });
            }

            var capture = Capture();
            await Task.Delay(150);
            Assert.False(capture.IsCompleted,
                "AP invoice capture must wait for the shared company-accounting-configuration lock before reading its supplier.");

            await using (var deactivate = db.NewContext(f.CompanyId))
            {
                var supplier = await deactivate.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
                supplier.IsActive = false;
                await deactivate.SaveChangesAsync();
            }

            await held.CommitAsync();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
            Assert.Contains("inactive supplier", error.Message, StringComparison.OrdinalIgnoreCase);

            await using var verify = db.NewContext(f.CompanyId);
            Assert.Empty(await verify.ApInvoices.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
        }

        [PostgresFact]
        public async Task AP_posting_preserves_captured_WHT_amount_when_supplier_rate_changes_after_draft()
        {
            await using var db = await TestDb.CreateAsync();
            var f = await SeedAsync(db, duplicateItemLines: false);

            Guid invoiceId;
            decimal capturedWht;
            await using (var capture = db.NewContext(f.CompanyId))
            {
                var supplier = await capture.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
                supplier.WhtApplicable = true;
                supplier.WhtRate = 0.05m;
                await capture.SaveChangesAsync();

                var (ap, _) = Services(capture);
                var invoice = await ap.CreateInvoiceAsync(f.CompanyId, f.SupplierId,
                    new DateTime(2026, 12, 20), "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Consulting", 1m, 100m, null, f.ExpenseAccountId) });
                invoiceId = invoice.Id;
                capturedWht = invoice.WhtAmount;
                Assert.Equal(5m, capturedWht);
                Assert.Equal(95m, invoice.Outstanding);
            }

            await using (var rateChange = db.NewContext(f.CompanyId))
            {
                var supplier = await rateChange.Suppliers.SingleAsync(x => x.Id == f.SupplierId);
                supplier.WhtRate = 0.10m;
                await rateChange.SaveChangesAsync();
            }

            await using var posting = db.NewContext(f.CompanyId);
            var (postingService, _) = Services(posting);
            var posted = await postingService.PostInvoiceAsync(f.CompanyId, invoiceId,
                f.ApControlAccountId, f.VatAccountId, f.WhtAccountId);
            Assert.Equal(InvoiceStatus.Posted, posted.Status);
            Assert.Equal(capturedWht, posted.WhtAmount);

            var journal = await posting.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.Id == posted.JournalEntryId);
            Assert.Equal(capturedWht, journal.Lines.Where(x => x.GlAccountId == f.WhtAccountId)
                .Sum(x => x.Credit));
            Assert.Equal(95m, journal.Lines.Where(x => x.GlAccountId == f.ApControlAccountId)
                .Sum(x => x.Credit));
        }

    }
}
