using System.Reflection;
using ApexERP.API.Authorization;
using ApexERP.API.Controllers;
using ApexERP.Application.Security;
using Xunit;

namespace ApexERP.Tests;

public sealed class BankStatementImportPermissionTests
{
    [Fact]
    public void Bank_statement_import_actions_use_cash_bank_and_control_permissions()
    {
        var expected = new Dictionary<string, string>
        {
            [nameof(BankStatementImportController.GetImports)] = Permissions.CashBankRead,
            [nameof(BankStatementImportController.GetImport)] = Permissions.CashBankRead,
            [nameof(BankStatementImportController.Upload)] = Permissions.CashBankWrite,
            [nameof(BankStatementImportController.SubmitAuthentication)] = Permissions.CashBankWrite,
            [nameof(BankStatementImportController.GetConfiguredAuthenticationProviders)] = Permissions.CashBankRead,
            [nameof(BankStatementImportController.AuthenticateProvider)] = Permissions.ControlsBankRecCertify,
            [nameof(BankStatementImportController.Authenticate)] = Permissions.ControlsBankRecCertify,
            [nameof(BankStatementImportController.MatchTransaction)] = Permissions.ControlsBankRecCertify,
            [nameof(BankStatementImportController.ExcludeTransaction)] = Permissions.ControlsBankRecCertify,
            [nameof(BankStatementImportController.CertifyCompleteness)] = Permissions.ControlsBankRecCertify,
            [nameof(CashBankController.ImportStatementLines)] = Permissions.CashBankWrite,
            [nameof(CashBankController.ManualReconcile)] = Permissions.ControlsBankRecCertify
        };

        foreach (var (methodName, permission) in expected)
        {
            var controllerType = methodName is nameof(CashBankController.ImportStatementLines) or nameof(CashBankController.ManualReconcile)
                ? typeof(CashBankController)
                : typeof(BankStatementImportController);
            var method = controllerType.GetMethod(methodName);
            Assert.NotNull(method);
            var attribute = method!.GetCustomAttribute<HasPermissionAttribute>();
            Assert.True(attribute != null && attribute.Permission == permission,
                $"{controllerType.Name}.{methodName} must require {permission}; actual: {attribute?.Permission ?? "<missing>"}.");
        }
    }
}
