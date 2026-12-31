using System.Security.Claims;
using System.Text.Json;
using ApexERP.API.Controllers;
using ApexERP.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ApSupplierResponseSecurityIntegrationTests
{
    [PostgresFact]
    public async Task Supplier_register_and_create_responses_never_expose_raw_bank_coordinates()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        const string existingAccount = "EXISTING-ACCOUNT-SECRET-001";
        const string newAccount = "NEW-ACCOUNT-SECRET-002";

        await using (var seed = db.NewContext(companyId, userId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "AP supplier response security",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Suppliers.Add(new Supplier
            {
                CompanyId = companyId, Code = "SEC-001", Name = "Existing supplier",
                BankName = "Confidential Existing Bank", BankAccountNo = existingAccount,
                BankBranch = "Confidential Existing Branch"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, userId);
        var controller = new ApController(ctx, null!, null!, null!, null!, null!, null!)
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

        var listResult = Assert.IsType<OkObjectResult>(await controller.GetSuppliers(default));
        var listJson = JsonSerializer.Serialize(listResult.Value);
        Assert.Contains("Existing supplier", listJson);
        Assert.DoesNotContain(existingAccount, listJson);
        Assert.DoesNotContain("Confidential Existing Bank", listJson);
        Assert.DoesNotContain("Confidential Existing Branch", listJson);
        Assert.DoesNotContain("BankAccountNo", listJson);
        Assert.DoesNotContain("BankName", listJson);
        Assert.DoesNotContain("BankBranch", listJson);

        var createResult = Assert.IsType<OkObjectResult>(await controller.CreateSupplier(
            new CreateSupplierRequest("SEC-002", "New supplier", null, null, "USD", null, null,
                30, false, 0m, "Confidential New Bank", newAccount, "Confidential New Branch"), CancellationToken.None));
        var createJson = JsonSerializer.Serialize(createResult.Value);
        Assert.Contains("New supplier", createJson);
        Assert.DoesNotContain(newAccount, createJson);
        Assert.DoesNotContain("Confidential New Bank", createJson);
        Assert.DoesNotContain("Confidential New Branch", createJson);

        var persisted = await ctx.Suppliers.SingleAsync(x => x.CompanyId == companyId && x.Code == "SEC-002");
        Assert.Equal(newAccount, persisted.BankAccountNo);
        Assert.Equal("Confidential New Bank", persisted.BankName);
        Assert.Equal("Confidential New Branch", persisted.BankBranch);
    }
}
