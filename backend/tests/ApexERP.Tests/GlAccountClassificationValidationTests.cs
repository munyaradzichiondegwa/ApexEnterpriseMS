using ApexERP.API.Controllers;
using ApexERP.Domain.Common;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace ApexERP.Tests;

public sealed class GlAccountClassificationValidationTests
{
    [Fact]
    public async Task Bank_designation_cannot_auto_classify_a_liability_as_cash_equivalents()
    {
        var controller = new GlController(null!, null!, null!, null!, null!, null!);
        var request = new CreateGlAccountRequest(
            "2000", "Bank overdraft", GlAccountType.Liability, null, null,
            "USD", IsBankAccount: true, IsControlAccount: false);

        var result = await controller.CreateAccount(request, CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
    }
}
