using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashBankLegacyEndpointSecurityTests
{
    [PostgresFact]
    public async Task Unauthenticated_legacy_statement_import_and_manual_reconcile_are_disabled()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var bankTransactionId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Legacy bank endpoint security",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                IsActive = true, IsPostable = true, IsBankAccount = true
            });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
                AccountNo = "BANK-LEGACY-001", BankName = "Test Bank",
                Currency = "USD", GlAccountId = bankGlAccountId
            });
            seed.BankTransactions.Add(new BankTransaction
            {
                Id = bankTransactionId, CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = DateTime.UtcNow.Date, Description = "Unmatched cashbook item",
                Debit = 10m, Reference = "LEGACY-001", IsReconciled = false
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId);
        var controller = new CashBankController(context, null!);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("company_id", companyId.ToString()),
                    new Claim("sub", userId.ToString())
                }, "integration-test"))
            }
        };

        var legacyImport = await controller.ImportStatementLines(bankAccountId, new List<ImportBankLineRequest>());
        Assert.Equal(StatusCodes.Status410Gone, Assert.IsType<ObjectResult>(legacyImport).StatusCode);
        var legacyReconcile = await controller.ManualReconcile(bankTransactionId);
        Assert.Equal(StatusCodes.Status410Gone, Assert.IsType<ObjectResult>(legacyReconcile).StatusCode);

        var unchanged = await context.BankTransactions.SingleAsync(x => x.Id == bankTransactionId);
        Assert.False(unchanged.IsReconciled);
    }
}
