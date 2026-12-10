using System.Reflection;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class AccountingPolicyNoteTests
{
    private static string BuildNote(Company company)
    {
        var method = typeof(NotesToFinancialStatementsService).GetMethod(
            "BuildAccountingPoliciesNote",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        var result = method!.Invoke(null, new object[] { company });
        return Assert.IsType<string>(result);
    }

    [Fact]
    public void AccrualPolicyNote_DoesNotPrescribeAFrameworkOrClaimCompliance()
    {
        var company = new Company
        {
            AccountingBasis = AccountingBasis.Accrual,
            FunctionalCurrency = "ZWL"
        };

        var note = BuildNote(company);

        Assert.Contains("accrual-basis reporting", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("effective reporting framework", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not certify framework compliance", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ZWL", note);
        Assert.DoesNotContain("FIFO", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IAS 16", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IFRS 15", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CashPolicyNote_DoesNotDescribeCashBasisAsAccrualOrCertifyIpsas()
    {
        var company = new Company
        {
            AccountingBasis = AccountingBasis.Cash,
            FunctionalCurrency = "USD"
        };

        var note = BuildNote(company);

        Assert.Contains("cash-basis reporting", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not assert IPSAS Cash Basis compliance", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("does not convert accrual schedules into cash-basis statements", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("accrual-basis reporting", note, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IFRS 15", note, StringComparison.OrdinalIgnoreCase);
    }
}
