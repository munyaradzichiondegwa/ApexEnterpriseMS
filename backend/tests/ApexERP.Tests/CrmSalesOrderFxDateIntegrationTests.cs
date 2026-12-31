using ApexERP.Application.Services;
using ApexERP.API.Controllers;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Tests;

public sealed class CrmSalesOrderFxDateIntegrationTests
{
    [PostgresFact]
    public async Task Sales_order_conversion_uses_order_date_for_invoice_and_effective_fx_rate()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var cogsId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var vatId = Guid.NewGuid();
        var orderDate = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "CRM FX date tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "CRM FX date company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "CRM-FX-CUSTOMER",
                Name = "Foreign currency customer", Currency = "EUR", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1000", Name = "Inventory", Type = GlAccountType.Asset, IsActive = true },
                new GlAccount { Id = cogsId, CompanyId = companyId, Code = "5000", Name = "Cost of sales", Type = GlAccountType.Expense, IsActive = true },
                new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, IsActive = true },
                new GlAccount { Id = vatId, CompanyId = companyId, Code = "2100", Name = "VAT control", Type = GlAccountType.Liability, IsActive = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "CRM-FX-ITEM", Name = "Test item",
                AssetAccountId = assetId, CogsAccountId = cogsId, SalesAccountId = incomeId,
                IsActive = true
            });
            seed.ExchangeRates.AddRange(
                new ExchangeRate
                {
                    CompanyId = companyId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 11, 5), Rate = 1.10m,
                    RateSource = "Order-date test", SourceReference = "FX-ORDER-DATE",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc)
                },
                new ExchangeRate
                {
                    CompanyId = companyId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 12, 1), Rate = 1.25m,
                    RateSource = "Later rate must not apply", SourceReference = "FX-LATER",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var crm = new CrmService(context, new ArService(context, gl));
        var order = await crm.CreateSalesOrderAsync(companyId, customerId, orderDate,
            new[] { new SalesOrderLineRequest(itemId, 2m, 50m) });
        Assert.Equal("EUR", order.Currency);
        order.Status = SalesOrderStatus.Confirmed;
        await context.SaveChangesAsync();
        var customer = await context.Customers.SingleAsync(x => x.Id == customerId);
        customer.Currency = "GBP";
        await context.SaveChangesAsync();

        async Task<ArInvoice> ConvertFromIndependentRequestAsync()
        {
            var actorId = Guid.NewGuid();
            await using var requestContext = db.NewContext(companyId, actorId, tenantId);
            var requestAudit = new AuditService(requestContext);
            var requestGl = new GlPostingService(requestContext, requestAudit, new JournalControlOptions());
            var requestCrm = new CrmService(requestContext, new ArService(requestContext, requestGl));
            var controller = new CrmController(requestContext, requestCrm, requestAudit);
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("sub", actorId.ToString()),
                        new Claim("company_id", companyId.ToString()),
                        new Claim("tenant_id", tenantId.ToString()),
                        new Claim("role", "Administrator")
                    }, "crm-conversion-acceptance"))
                }
            };
            var response = await controller.ConvertToInvoice(order.Id,
                new ConvertToInvoiceRequest(incomeId, vatId));
            return Assert.IsType<ArInvoice>(Assert.IsType<OkObjectResult>(response).Value);
        }

        // A legacy order without the immutable currency snapshot must not inherit a
        // later customer-currency change and be silently redenominated at invoice time.
        order.Currency = null;
        await context.SaveChangesAsync();
        var missingCurrency = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            crm.ConvertToInvoiceAsync(companyId, order.Id, incomeId, vatId));
        Assert.Contains("no valid transaction-currency snapshot", missingCurrency.Message);
        order.Currency = "EUR";
        await context.SaveChangesAsync();

        // Two separate DbContexts model two API instances racing to invoice the same order.
        var converted = await Task.WhenAll(
            ConvertFromIndependentRequestAsync(),
            ConvertFromIndependentRequestAsync());
        Assert.Equal(converted[0].Id, converted[1].Id);

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var invoice = await verify.ArInvoices.SingleAsync(x => x.Id == converted[0].Id);
        var persistedOrder = await verify.SalesOrders.SingleAsync(x => x.Id == order.Id);
        Assert.Single(await verify.ArInvoices.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.Single(await verify.AuditLogs.Where(x => x.CompanyId == companyId &&
            x.EntityId == order.Id && x.Action == "CRM.SalesOrderInvoiced").ToListAsync());
        Assert.Equal(orderDate, invoice.InvoiceDate);
        Assert.Equal(1.10m, invoice.ExchangeRate);
        Assert.Equal("EUR", invoice.Currency);
        Assert.Equal("EUR", persistedOrder.Currency);
        Assert.Equal(SalesOrderStatus.Invoiced, persistedOrder.Status);
        Assert.Equal(invoice.Id, persistedOrder.ArInvoiceId);
    }

    [PostgresFact]
    public async Task Sales_order_confirmation_reserves_stock_and_blocks_overcommitment()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var inventoryAssetId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        var vatControlAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Sales reservation tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Sales reservation company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "RESERVE-CUSTOMER",
                Name = "Reservation customer", Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = inventoryAssetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeAccountId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatControlAccountId, CompanyId = companyId, Code = "2100", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "RESERVE-ITEM",
                Name = "Reservable item", QuantityOnHand = 5m, AverageCost = 10m, IsActive = true,
                AssetAccountId = inventoryAssetId, CogsAccountId = cogsAccountId, ValuationMethod = ValuationMethod.AVCO
            });
            // The reservation-release assertion below performs a real adjustment issue.
            // Configure its loss account so the test exercises the complete inventory posting path.
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId",
                Value = cogsAccountId.ToString()
            });
            await seed.SaveChangesAsync();
        }

        Guid firstOrderId;
        Guid secondOrderId;
        await using (var create = db.NewContext(companyId, userId, tenantId))
        {
            var audit = new AuditService(create);
            var gl = new GlPostingService(create, audit, new JournalControlOptions());
            var crm = new CrmService(create, new ArService(create, gl));
            var first = await crm.CreateSalesOrderAsync(companyId, customerId, new DateTime(2026, 12, 20),
                new[] { new SalesOrderLineRequest(itemId, 4m, 20m) });
            var second = await crm.CreateSalesOrderAsync(companyId, customerId, new DateTime(2026, 12, 20),
                new[] { new SalesOrderLineRequest(itemId, 2m, 20m) });
            firstOrderId = first.Id;
            secondOrderId = second.Id;
        }

        async Task<IActionResult> ConfirmAsync(Guid orderId)
        {
            await using var request = db.NewContext(companyId, userId, tenantId);
            var audit = new AuditService(request);
            var gl = new GlPostingService(request, audit, new JournalControlOptions());
            var inventory = new InventoryService(request, gl);
            var controller = new CrmController(request, new CrmService(request, new ArService(request, gl)), audit, inventory)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("sub", userId.ToString()),
                            new Claim("company_id", companyId.ToString()),
                            new Claim("tenant_id", tenantId.ToString()),
                            new Claim("role", "Administrator")
                        }, "sales-reservation-test"))
                    }
                }
            };
            return await controller.ConfirmSalesOrder(orderId);
        }

        var firstResponse = await ConfirmAsync(firstOrderId);
        Assert.IsType<OkObjectResult>(firstResponse);

        await using (var reservedIssueContext = db.NewContext(companyId, userId, tenantId))
        {
            var reservedIssueAudit = new AuditService(reservedIssueContext);
            var reservedIssueGl = new GlPostingService(reservedIssueContext, reservedIssueAudit, new JournalControlOptions());
            var reservedIssue = new InventoryService(reservedIssueContext, reservedIssueGl);
            var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reservedIssue.IssueAsync(companyId, itemId, null, 2m, new DateTime(2026, 12, 21),
                    MovementType.Adjustment, "NON-SALES-ISSUE"));
            Assert.Contains("reserved for confirmed sales orders", blocked.Message);
        }

        await using (var fulfilmentContext = db.NewContext(companyId, userId, tenantId))
        {
            var fulfilmentAudit = new AuditService(fulfilmentContext);
            var fulfilmentGl = new GlPostingService(fulfilmentContext, fulfilmentAudit, new JournalControlOptions());
            var fulfilmentInventory = new InventoryService(fulfilmentContext, fulfilmentGl);
            var fulfilmentController = new CrmController(fulfilmentContext,
                new CrmService(fulfilmentContext, new ArService(fulfilmentContext, fulfilmentGl)),
                fulfilmentAudit, fulfilmentInventory)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("sub", userId.ToString()),
                            new Claim("company_id", companyId.ToString()),
                            new Claim("tenant_id", tenantId.ToString()),
                            new Claim("role", "Administrator")
                        }, "sales-fulfilment-test"))
                    }
                }
            };
            var orderLine = await fulfilmentContext.SalesOrderLines.SingleAsync(x => x.SalesOrderId == firstOrderId);
            var draftNote = await fulfilmentController.CreateDeliveryNote(firstOrderId,
                new CreateDeliveryNoteRequest(new DateTime(2026, 12, 21), null, "Test carrier", "TEST-VEHICLE",
                    "Receiving officer", "Receiving officer", DateTime.UtcNow, "acceptance://signed-proof/partial-1",
                    new List<DeliveryNoteLineRequest> { new(orderLine.Id, 2m) }), CancellationToken.None);
            var note = Assert.IsType<DeliveryNote>(Assert.IsType<OkObjectResult>(draftNote).Value);
            // Untracked items must not accept arbitrary trace selections, and a rejected
            // posting must leave the draft and inventory untouched.
            var invalidTrace = await fulfilmentController.PostDeliveryNote(note.Id,
                new PostDeliveryNoteRequest(new List<DeliveryNoteTraceSelection>
                {
                    new(note.Lines.Single().Id, Guid.NewGuid(), 2m)
                }), CancellationToken.None);
            Assert.IsType<ConflictObjectResult>(invalidTrace);
            Assert.Equal("Draft", (await fulfilmentContext.DeliveryNotes.AsNoTracking()
                .SingleAsync(x => x.Id == note.Id)).Status);
            Assert.False(await fulfilmentContext.InventoryMovements.AnyAsync(x =>
                x.DeliveryNoteId == note.Id && x.MovementType == MovementType.Sale));

            var postedNote = await fulfilmentController.PostDeliveryNote(note.Id, null, CancellationToken.None);
            Assert.IsType<OkObjectResult>(postedNote);
            Assert.Equal("Posted", (await fulfilmentContext.DeliveryNotes.SingleAsync(x => x.Id == note.Id)).Status);
            Assert.Equal(2m, await fulfilmentContext.InventoryMovements.Where(x =>
                x.DeliveryNoteId == note.Id && x.MovementType == MovementType.Sale)
                .SumAsync(x => (decimal?)(-x.Quantity)) ?? 0m);

            var postedCancellation = Assert.IsType<ConflictObjectResult>(
                await fulfilmentController.CancelDeliveryNote(note.Id,
                    new CancelDeliveryNoteRequest("Attempt to cancel posted dispatch"), CancellationToken.None));
            Assert.Contains("only draft delivery notes", postedCancellation.Value!.GetType()
                .GetProperty("error")!.GetValue(postedCancellation.Value)!.ToString()!.ToLowerInvariant());

            var cancellableDraftResult = await fulfilmentController.CreateDeliveryNote(firstOrderId,
                new CreateDeliveryNoteRequest(new DateTime(2026, 12, 21), null, null, null,
                    "Receiving officer", "Receiving officer", DateTime.UtcNow, "acceptance://signed-proof/unused",
                    new List<DeliveryNoteLineRequest> { new(orderLine.Id, 1m) }), CancellationToken.None);
            var cancellableDraft = Assert.IsType<DeliveryNote>(
                Assert.IsType<OkObjectResult>(cancellableDraftResult).Value);
            var cancelledDraft = await fulfilmentController.CancelDeliveryNote(cancellableDraft.Id,
                new CancelDeliveryNoteRequest("Dispatch was not released by the warehouse"), CancellationToken.None);
            Assert.Equal("Cancelled", Assert.IsType<DeliveryNote>(
                Assert.IsType<OkObjectResult>(cancelledDraft).Value).Status);
            Assert.False(await fulfilmentContext.InventoryMovements.AnyAsync(x =>
                x.DeliveryNoteId == cancellableDraft.Id));
            // A partial dispatch releases only the dispatched portion of the order's stock reservation.
            await fulfilmentInventory.IssueAsync(companyId, itemId, null, 1m,
                new DateTime(2026, 12, 21), MovementType.Adjustment, "POST-PARTIAL-DISPATCH-AVAILABLE-STOCK");

            await using (var tamperContext = db.NewContext(companyId, userId, tenantId))
            {
                var posted = await tamperContext.DeliveryNotes.SingleAsync(x => x.Id == note.Id);
                posted.RecipientName = "Unauthorised alteration";
                await Assert.ThrowsAsync<DbUpdateException>(() => tamperContext.SaveChangesAsync());
            }

            // The legacy all-at-once endpoint must dispatch only the remaining quantity,
            // not duplicate the portion already posted through the delivery-note workflow.
            var fulfilled = await fulfilmentController.FulfillSalesOrder(firstOrderId,
                new FulfillSalesOrderRequest(null, new DateTime(2026, 12, 21),
                    "Receiving officer", "Receiving officer", DateTime.UtcNow,
                    "acceptance://signed-proof/legacy-fulfilment"), CancellationToken.None);
            Assert.IsType<OkObjectResult>(fulfilled);
            var invoice = await fulfilmentController.ConvertToInvoice(firstOrderId,
                new ConvertToInvoiceRequest(incomeAccountId, vatControlAccountId));
            Assert.IsType<OkObjectResult>(invoice);

            var cancellationBlocked = Assert.IsType<ConflictObjectResult>(
                await fulfilmentController.CancelSalesOrder(firstOrderId,
                    new CancelSalesOrderRequest("Attempt to cancel fulfilled order"), CancellationToken.None));
            Assert.Contains("Only draft or confirmed", cancellationBlocked.Value!.GetType()
                .GetProperty("error")!.GetValue(cancellationBlocked.Value)!.ToString());
        }

        var secondResponse = await ConfirmAsync(secondOrderId);
        var conflict = Assert.IsType<ConflictObjectResult>(secondResponse);
        Assert.Contains("Insufficient eligible unreserved stock", conflict.Value!.GetType()
            .GetProperty("error")!.GetValue(conflict.Value)!.ToString());

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var fulfilledOrder = await verify.SalesOrders.SingleAsync(x => x.Id == firstOrderId);
        Assert.Equal(SalesOrderStatus.Fulfilled, fulfilledOrder.Status);
        Assert.NotNull(fulfilledOrder.ArInvoiceId);
        Assert.Single(await verify.ArInvoices.Where(x => x.Id == fulfilledOrder.ArInvoiceId).ToListAsync());
        Assert.Equal(SalesOrderStatus.Draft,
            (await verify.SalesOrders.SingleAsync(x => x.Id == secondOrderId)).Status);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(2, await verify.InventoryMovements.CountAsync(x => x.MovementType == MovementType.Sale));
        var deliveryMovements = await verify.InventoryMovements
            .Where(x => x.DeliveryNoteId != null).ToListAsync();
        Assert.Equal(2, deliveryMovements.Count);
        Assert.All(deliveryMovements, movement =>
        {
            Assert.Equal(firstOrderId, movement.SalesOrderId);
            Assert.NotNull(movement.DeliveryNoteLineId);
        });
        Assert.Equal(2, await verify.DeliveryNotes.CountAsync(x =>
            x.SalesOrderId == firstOrderId && x.Status == "Posted"));
        Assert.Equal(3, await verify.JournalEntries.CountAsync());
        Assert.Equal(2, await verify.SalesOrders.CountAsync(x => x.CompanyId == companyId));

        await using var reservationContext = db.NewContext(companyId, userId, tenantId);
        var reservationAudit = new AuditService(reservationContext);
        var reservationGl = new GlPostingService(reservationContext, reservationAudit, new JournalControlOptions());
        var inventoryController = new InventoryController(reservationContext,
            new InventoryService(reservationContext, reservationGl))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("sub", userId.ToString()),
                        new Claim("company_id", companyId.ToString()),
                        new Claim("tenant_id", tenantId.ToString()),
                        new Claim("role", "Administrator")
                    }, "inventory-reservation-test"))
                }
            }
        };
        var reservationResponse = Assert.IsType<OkObjectResult>(
            await inventoryController.GetReservations(CancellationToken.None));
        var reservation = ((System.Collections.IEnumerable)reservationResponse.Value!)
            .Cast<object>().Single();
        Assert.Equal(0m, reservation.GetType().GetProperty("ReservedQuantity")!.GetValue(reservation));
        // Both remaining units were dispatched or issued as an adjustment.
        Assert.Equal(0m, reservation.GetType().GetProperty("AvailableQuantity")!.GetValue(reservation));
    }

    [PostgresFact]
    public async Task CRM_lead_creation_is_server_scoped_validated_and_audited()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "CRM lead tenant", IsActive = true },
                new CustomerOrganisation { Id = otherTenantId, Name = "Other CRM tenant", IsActive = true });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "CRM lead company", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = otherCompanyId, TenantId = otherTenantId, Name = "Other CRM company", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var crm = new CrmService(context, new ArService(context, gl));
        var controller = new CrmController(context, crm, new AuditService(context));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("sub", userId.ToString()),
                    new Claim("company_id", companyId.ToString()),
                    new Claim("tenant_id", tenantId.ToString()),
                    new Claim("role", "Administrator")
                }, "crm-integration-test"))
            }
        };

        var invalid = await controller.CreateLead(
            new CreateCrmLeadRequest(" ", null, null, null, null, -1m, null));
        Assert.IsType<BadRequestObjectResult>(invalid);
        Assert.Empty(await context.CrmLeads.ToListAsync());

        var created = Assert.IsType<OkObjectResult>(await controller.CreateLead(
            new CreateCrmLeadRequest("  New prospect  ", "  prospect@example.test ", null,
                "  Prospect Limited  ", "  Referral  ", 250m, "  Initial contact  ")));
        var lead = Assert.IsType<CrmLead>(created.Value);
        Assert.Equal(companyId, lead.CompanyId);
        Assert.NotEqual(otherCompanyId, lead.CompanyId);
        Assert.Equal("New prospect", lead.Name);
        Assert.Equal("prospect@example.test", lead.Email);
        Assert.Equal("Prospect Limited", lead.CompanyName);
        Assert.Equal("Referral", lead.Source);
        Assert.Equal(LeadStatus.New, lead.Status);
        Assert.Null(lead.AssignedTo);
        Assert.Single(await context.AuditLogs.Where(x =>
            x.CompanyId == companyId && x.EntityId == lead.Id && x.Action == "CRM.LeadCreated").ToListAsync());

        // The lead pipeline rejects skipped stages, audits accepted transitions,
        // permits an explicit Lost -> Contacted re-opening, and keeps Won terminal.
        var skippedStage = Assert.IsType<ConflictObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Qualified, CancellationToken.None));
        Assert.Contains("cannot move from New to Qualified",
            skippedStage.Value!.GetType().GetProperty("error")!.GetValue(skippedStage.Value)!.ToString());

        var contacted = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Contacted, CancellationToken.None));
        Assert.Equal(LeadStatus.Contacted, Assert.IsType<CrmLead>(contacted.Value).Status);

        var qualified = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Qualified, CancellationToken.None));
        Assert.Equal(LeadStatus.Qualified, Assert.IsType<CrmLead>(qualified.Value).Status);

        var lost = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Lost, CancellationToken.None));
        Assert.Equal(LeadStatus.Lost, Assert.IsType<CrmLead>(lost.Value).Status);

        var reopened = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Contacted, CancellationToken.None));
        Assert.Equal(LeadStatus.Contacted, Assert.IsType<CrmLead>(reopened.Value).Status);

        var sameStatus = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Contacted, CancellationToken.None));
        Assert.Equal(LeadStatus.Contacted, Assert.IsType<CrmLead>(sameStatus.Value).Status);

        var requalified = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Qualified, CancellationToken.None));
        Assert.Equal(LeadStatus.Qualified, Assert.IsType<CrmLead>(requalified.Value).Status);

        var won = Assert.IsType<OkObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Won, CancellationToken.None));
        Assert.Equal(LeadStatus.Won, Assert.IsType<CrmLead>(won.Value).Status);

        var terminal = Assert.IsType<ConflictObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, LeadStatus.Lost, CancellationToken.None));
        Assert.Contains("cannot move from Won to Lost",
            terminal.Value!.GetType().GetProperty("error")!.GetValue(terminal.Value)!.ToString());

        var unknownStatus = Assert.IsType<BadRequestObjectResult>(
            await controller.UpdateLeadStatus(lead.Id, (LeadStatus)999, CancellationToken.None));
        Assert.NotNull(unknownStatus.Value);

        Assert.Equal(6, await context.AuditLogs.CountAsync(x =>
            x.CompanyId == companyId && x.EntityId == lead.Id && x.Action == "CRM.LeadStatusChanged"));
        Assert.Equal(LeadStatus.Won, (await context.CrmLeads.SingleAsync(x => x.Id == lead.Id)).Status);
    }

    [PostgresFact]
    public async Task Sales_order_confirmation_does_not_double_deduct_expired_stock_already_in_quarantine()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var inventoryAssetId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        var vatControlAccountId = Guid.NewGuid();
        var expiredMovementId = Guid.NewGuid();
        var goodMovementId = Guid.NewGuid();
        var expiredLotId = Guid.NewGuid();
        var goodLotId = Guid.NewGuid();
        var today = DateTime.UtcNow.Date;

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Quarantine reservation tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Quarantine reservation company",
                FunctionalCurrency = "USD", BaseCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "QUARANTINE-CUSTOMER",
                Name = "Quarantine customer", Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = inventoryAssetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeAccountId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = vatControlAccountId, CompanyId = companyId, Code = "2100", Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "QUARANTINE-ITEM",
                Name = "Lot-controlled stock", QuantityOnHand = 5m, AverageCost = 10m, IsActive = true,
                AssetAccountId = inventoryAssetId, CogsAccountId = cogsAccountId,
                ValuationMethod = ValuationMethod.AVCO, RequiresLotTracking = true, RequiresExpiryTracking = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement { Id = expiredMovementId, CompanyId = companyId, InventoryItemId = itemId, MovementDate = today.AddDays(-2), MovementType = MovementType.GRN, Quantity = 2m, UnitCost = 10m, Reference = "EXPIRED-QUARANTINED-RECEIPT" },
                new InventoryMovement { Id = goodMovementId, CompanyId = companyId, InventoryItemId = itemId, MovementDate = today.AddDays(-2), MovementType = MovementType.GRN, Quantity = 3m, UnitCost = 10m, Reference = "CURRENT-RECEIPT" });
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance { Id = expiredLotId, CompanyId = companyId, InventoryItemId = itemId, LotNumber = "LOT-EXPIRED-HELD", ExpiryDate = today.AddDays(-1), QuantityOnHand = 2m, UnitCost = 10m, SourceMovementId = expiredMovementId },
                new InventoryLotBalance { Id = goodLotId, CompanyId = companyId, InventoryItemId = itemId, LotNumber = "LOT-CURRENT", ExpiryDate = today.AddDays(30), QuantityOnHand = 3m, UnitCost = 10m, SourceMovementId = goodMovementId });
            await seed.SaveChangesAsync();
        }

        await using (var quarantineContext = db.NewContext(companyId, userId, tenantId))
        {
            var audit = new AuditService(quarantineContext);
            var gl = new GlPostingService(quarantineContext, audit, new JournalControlOptions());
            var inventory = new InventoryService(quarantineContext, gl);
            await inventory.SetLotQuarantineAsync(companyId, expiredLotId, true,
                "Expired batch held for quality disposition", userId);
            var crm = new CrmService(quarantineContext, new ArService(quarantineContext, gl));
            var usableOrder = await crm.CreateSalesOrderAsync(companyId, customerId, today,
                new[] { new SalesOrderLineRequest(itemId, 3m, 20m) });
            var blockedOrder = await crm.CreateSalesOrderAsync(companyId, customerId, today,
                new[] { new SalesOrderLineRequest(itemId, 1m, 20m) });

            CrmController CreateController()
            {
                return new CrmController(quarantineContext, crm, audit, inventory)
                {
                    ControllerContext = new ControllerContext
                    {
                        HttpContext = new DefaultHttpContext
                        {
                            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                            {
                                new Claim("sub", userId.ToString()),
                                new Claim("company_id", companyId.ToString()),
                                new Claim("tenant_id", tenantId.ToString()),
                                new Claim("role", "Administrator")
                            }, "quarantine-reservation-test"))
                        }
                    }
                };
            }

            Assert.IsType<OkObjectResult>(await CreateController().ConfirmSalesOrder(usableOrder.Id));
            var conflict = Assert.IsType<ConflictObjectResult>(
                await CreateController().ConfirmSalesOrder(blockedOrder.Id));
            Assert.Contains("Insufficient eligible unreserved stock", conflict.Value!.GetType()
                .GetProperty("error")!.GetValue(conflict.Value)!.ToString());

            var cancelled = Assert.IsType<OkObjectResult>(await CreateController().CancelSalesOrder(
                usableOrder.Id, new CancelSalesOrderRequest("Customer withdrew the order"), CancellationToken.None));
            Assert.Equal(SalesOrderStatus.Cancelled, Assert.IsType<SalesOrder>(cancelled.Value).Status);

            // Cancelling the confirmed order releases its reservation, allowing the
            // previously blocked order to be confirmed without changing physical stock.
            Assert.IsType<OkObjectResult>(await CreateController().ConfirmSalesOrder(blockedOrder.Id));
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(SalesOrderStatus.Cancelled, await verify.SalesOrders.Where(x =>
            x.CompanyId == companyId && x.Id != Guid.Empty && x.Status == SalesOrderStatus.Cancelled)
            .Select(x => x.Status).SingleAsync());
        Assert.Equal(SalesOrderStatus.Confirmed, await verify.SalesOrders.Where(x =>
            x.CompanyId == companyId && x.Status == SalesOrderStatus.Confirmed).Select(x => x.Status).SingleAsync());
        Assert.Equal(5m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Single(await verify.AuditLogs.Where(x => x.CompanyId == companyId &&
            x.Action == "CRM.SalesOrderCancelled").ToListAsync());
        Assert.True((await verify.InventoryLotBalances.SingleAsync(x => x.Id == expiredLotId)).IsQuarantined);
    }

    [PostgresFact]
    public async Task Sales_quote_versions_require_independent_approval_and_convert_idempotently()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var creatorId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Quote lifecycle tenant", IsActive = true });
            seed.Companies.Add(new Company
                { Id = companyId, TenantId = tenantId, Name = "Quote lifecycle company",
                  BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Customers.Add(new Customer
                { Id = customerId, CompanyId = companyId, Code = "QUOTE-CUSTOMER",
                  Name = "Quote customer", Currency = "USD", IsActive = true });
            seed.InventoryItems.Add(new InventoryItem
                { Id = itemId, CompanyId = companyId, Sku = "QUOTE-ITEM",
                  Name = "Quote item", IsActive = true });
            await seed.SaveChangesAsync();
        }

        async Task<IActionResult> ActAsync(Guid actorId, Func<CrmController, Task<IActionResult>> action)
        {
            await using var context = db.NewContext(companyId, actorId, tenantId);
            var audit = new AuditService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var crm = new CrmService(context, new ArService(context, gl));
            var controller = new CrmController(context, crm, audit)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("sub", actorId.ToString()),
                            new Claim("company_id", companyId.ToString()),
                            new Claim("tenant_id", tenantId.ToString()),
                            new Claim("role", "Administrator")
                        }, "sales-quote-lifecycle-test"))
                    }
                }
            };
            return await action(controller);
        }

        var quoteDate = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        var expiry = quoteDate.AddDays(30);
        var created = Assert.IsType<SalesQuote>(Assert.IsType<OkObjectResult>(
            await ActAsync(creatorId, c => c.CreateSalesQuote(
                new CreateSalesQuoteRequest(customerId, quoteDate, expiry,
                    new List<SalesQuoteLineRequest> { new(itemId, 2m, 15m) }, "Initial offer"),
                CancellationToken.None))).Value);
        Assert.Equal("Draft", created.Status);
        Assert.Equal(1, created.CurrentVersion);
        Assert.Equal("USD", System.Text.Json.JsonSerializer.Deserialize<List<SalesQuoteVersionSnapshot>>(created.VersionsJson)!.Single().Currency);

        var submitted = Assert.IsType<SalesQuote>(Assert.IsType<OkObjectResult>(
            await ActAsync(creatorId, c => c.SubmitSalesQuote(created.Id, CancellationToken.None))).Value);
        Assert.Equal("PendingApproval", submitted.Status);

        var selfApproval = await ActAsync(creatorId, c => c.ApproveSalesQuote(created.Id, CancellationToken.None));
        Assert.IsType<ConflictObjectResult>(selfApproval);

        var rejected = Assert.IsType<SalesQuote>(Assert.IsType<OkObjectResult>(
            await ActAsync(approverId, c => c.RejectSalesQuote(created.Id,
                new SalesQuoteDecisionRequest("Commercial terms need correction."), CancellationToken.None))).Value);
        Assert.Equal("Rejected", rejected.Status);
        Assert.Equal("Commercial terms need correction.", rejected.DecisionReason);

        await using (var driftedCurrency = db.NewContext(companyId, tenantId: tenantId))
        {
            var customer = await driftedCurrency.Customers.SingleAsync(x => x.Id == customerId);
            customer.Currency = "EUR";
            await driftedCurrency.SaveChangesAsync();
        }
        var revisionCurrencyDrift = Assert.IsType<ConflictObjectResult>(
            await ActAsync(creatorId, c => c.ReviseSalesQuote(created.Id,
                new ReviseSalesQuoteRequest(expiry,
                    new List<SalesQuoteLineRequest> { new(itemId, 3m, 14m) }, "Revised offer"),
                CancellationToken.None)));
        Assert.Contains("customer currency changed", revisionCurrencyDrift.Value!.GetType()
            .GetProperty("error")!.GetValue(revisionCurrencyDrift.Value)!.ToString());
        await using (var restoredRevisionCurrency = db.NewContext(companyId, tenantId: tenantId))
        {
            var customer = await restoredRevisionCurrency.Customers.SingleAsync(x => x.Id == customerId);
            customer.Currency = "USD";
            await restoredRevisionCurrency.SaveChangesAsync();
        }

        var revised = Assert.IsType<SalesQuote>(Assert.IsType<OkObjectResult>(
            await ActAsync(creatorId, c => c.ReviseSalesQuote(created.Id,
                new ReviseSalesQuoteRequest(expiry,
                    new List<SalesQuoteLineRequest> { new(itemId, 3m, 14m) }, "Revised offer"),
                CancellationToken.None))).Value);
        Assert.Equal(2, revised.CurrentVersion);
        Assert.Equal("Draft", revised.Status);
        var history = System.Text.Json.JsonSerializer.Deserialize<List<SalesQuoteVersionSnapshot>>(revised.VersionsJson)!;
        Assert.Equal(2, history.Count);
        Assert.Equal(2m, history[0].Lines.Single().Quantity);
        Assert.Equal(15m, history[0].Lines.Single().UnitPrice);
        Assert.Equal(3m, history[1].Lines.Single().Quantity);
        Assert.Equal(14m, history[1].Lines.Single().UnitPrice);

        await ActAsync(creatorId, c => c.SubmitSalesQuote(created.Id, CancellationToken.None));
        var approved = Assert.IsType<SalesQuote>(Assert.IsType<OkObjectResult>(
            await ActAsync(approverId, c => c.ApproveSalesQuote(created.Id, CancellationToken.None))).Value);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approverId, approved.ApprovedBy);

        await using (var changedCurrency = db.NewContext(companyId, tenantId: tenantId))
        {
            var customer = await changedCurrency.Customers.SingleAsync(x => x.Id == customerId);
            customer.Currency = "EUR";
            await changedCurrency.SaveChangesAsync();
        }
        var currencyDrift = Assert.IsType<ConflictObjectResult>(
            await ActAsync(approverId, c => c.ConvertSalesQuote(created.Id, CancellationToken.None)));
        Assert.Contains("customer currency changed", currencyDrift.Value!.GetType()
            .GetProperty("error")!.GetValue(currencyDrift.Value)!.ToString());
        await using (var restoredCurrency = db.NewContext(companyId, tenantId: tenantId))
        {
            var customer = await restoredCurrency.Customers.SingleAsync(x => x.Id == customerId);
            customer.Currency = "USD";
            await restoredCurrency.SaveChangesAsync();
        }

        var firstOrder = Assert.IsType<SalesOrder>(Assert.IsType<OkObjectResult>(
            await ActAsync(approverId, c => c.ConvertSalesQuote(created.Id, CancellationToken.None))).Value);
        var retryOrder = Assert.IsType<SalesOrder>(Assert.IsType<OkObjectResult>(
            await ActAsync(approverId, c => c.ConvertSalesQuote(created.Id, CancellationToken.None))).Value);
        Assert.Equal(firstOrder.Id, retryOrder.Id);
        Assert.Equal(3m, firstOrder.Lines.Single().Quantity);
        Assert.Equal(14m, firstOrder.Lines.Single().UnitPrice);

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var persisted = await verify.SalesQuotes.SingleAsync(x => x.Id == created.Id);
        Assert.Equal("Converted", persisted.Status);
        Assert.Equal(firstOrder.Id, persisted.ConvertedSalesOrderId);
        Assert.Equal(2, persisted.CurrentVersion);
        Assert.Equal(1, await verify.SalesOrders.CountAsync(x => x.CompanyId == companyId));
        Assert.Equal(1, await verify.AuditLogs.CountAsync(x => x.CompanyId == companyId &&
            x.EntityId == created.Id && x.Action == "CRM.SalesQuoteConverted"));
    }

}
