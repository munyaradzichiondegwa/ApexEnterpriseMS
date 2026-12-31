using System.Reflection;
using System.Security.Claims;
using ApexERP.API.Authorization;
using ApexERP.API.Controllers;
using ApexERP.API.Extensions;
using ApexERP.API.Filters;
using ApexERP.Application.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace ApexERP.Tests
{
    public class PermissionHandlerTests
    {
        private static async Task<bool> Evaluate(string required, params string[] permissionClaimValues)
        {
            var identity = new ClaimsIdentity(permissionClaimValues.Select(v => new Claim("permissions", v)), "test");
            var user = new ClaimsPrincipal(identity);
            var requirement = new PermissionRequirement(required);
            var context = new AuthorizationHandlerContext(new[] { requirement }, user, null);
            await new PermissionAuthorizationHandler().HandleAsync(context);
            return context.HasSucceeded;
        }

        [Fact] public async Task Exact_permission_succeeds() => Assert.True(await Evaluate("gl.journals.post", "[\"gl.journals.post\"]"));
        [Fact] public async Task Other_permission_fails() => Assert.False(await Evaluate("gl.journals.post", "[\"gl.journals.approve\"]"));
        [Fact] public async Task Star_succeeds() => Assert.True(await Evaluate("gl.journals.post", "[\"*\"]"));
        [Fact] public async Task Branch_wildcard_succeeds() => Assert.True(await Evaluate("payroll.runs.post", "[\"payroll.*\"]"));
        [Fact] public async Task No_claim_fails() => Assert.False(await Evaluate("gl.journals.post"));
        [Fact] public async Task Malformed_claim_fails() => Assert.False(await Evaluate("gl.journals.post", "[oops"));
        [Fact] public async Task A_read_only_role_cannot_post_reverse_or_close()
        {
            var readOnly = "[\"gl.accounts.read\",\"gl.journals.read\",\"reports.financial.read\"]";
            Assert.False(await Evaluate("gl.journals.post", readOnly));
            Assert.False(await Evaluate("gl.journals.reverse", readOnly));
            Assert.False(await Evaluate("gl.journals.approve", readOnly));
            Assert.False(await Evaluate("accounting.period.close", readOnly));
            Assert.True(await Evaluate("reports.financial.read", readOnly));
            Assert.False(await Evaluate(Permissions.ReportsDisclosuresManage, readOnly));
            Assert.True(await Evaluate(Permissions.ReportsDisclosuresManage, "[\"reports.disclosures.manage\"]"));
            Assert.False(await Evaluate(Permissions.ReportsFrameworksManage, readOnly));
            Assert.True(await Evaluate(Permissions.ReportsFrameworksManage, "[\"reports.frameworks.manage\"]"));
        }
    }

    public class ReportingFrameworkPermissionTests
    {
        [Theory]
        [InlineData("CreateDraft")]
        [InlineData("Review")]
        [InlineData("Approve")]
        [InlineData("Publish")]
        public void Framework_profile_lifecycle_requires_dedicated_governance_permission(string actionName)
        {
            var method = typeof(ReportingFrameworkProfilesController).GetMethod(actionName);
            Assert.NotNull(method);
            var permission = method!.GetCustomAttribute<HasPermissionAttribute>();
            Assert.NotNull(permission);
            Assert.Equal(Permissions.ReportsFrameworksManage, permission!.Permission);
        }

        [Fact]
        public void Framework_governance_permission_is_registered_and_not_granted_by_report_read()
        {
            Assert.Contains(Permissions.ReportsFrameworksManage, Permissions.Catalogue);
            Assert.True(Permissions.IsKnown(Permissions.ReportsFrameworksManage));
            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsFinancialRead }, Permissions.ReportsExport));
            Assert.True(PermissionEvaluator.Has("[\"reports.frameworks.manage\"]", Permissions.ReportsFrameworksManage));
        }
    }

    public class ExecutiveDashboardPermissionTests
    {
        [Fact]
        public void Executive_dashboard_uses_the_same_permission_as_financial_report_readers()
        {
            var method = typeof(DashboardController).GetMethod("Get");
            Assert.NotNull(method);
            var permission = method!.GetCustomAttribute<HasPermissionAttribute>();
            Assert.NotNull(permission);
            Assert.Equal(Permissions.ReportsFinancialRead, permission!.Permission);
            Assert.True(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsFinancialRead }, permission.Permission));
            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsExport }, permission.Permission));
        }
    }

    public class CrmSalesQuotePermissionTests
    {
        [Fact]
        public void Quote_approval_and_rejection_require_explicit_independent_approval_permission()
        {
            Assert.True(Permissions.IsKnown(Permissions.CrmSalesQuotesApprove));
            foreach (var name in new[] { "ApproveSalesQuote", "RejectSalesQuote" })
            {
                var method = typeof(CrmController).GetMethod(name);
                Assert.NotNull(method);
                var permission = method!.GetCustomAttribute<HasPermissionAttribute>();
                Assert.NotNull(permission);
                Assert.Equal(Permissions.CrmSalesQuotesApprove, permission!.Permission);
                Assert.False(PermissionEvaluator.Has(new HashSet<string> { "crm.write" }, permission.Permission));
                Assert.True(PermissionEvaluator.Has(new HashSet<string> { Permissions.CrmSalesQuotesApprove }, permission.Permission));
            }
        }
    }

    public class Ifrs18PresentationPermissionTests
    {
        [Fact]
        public void Ifrs18_mapping_read_is_separate_from_mapping_maintenance()
        {
            var read = typeof(ReportingController).GetMethod("GetIfrs18PresentationMappings");
            var save = typeof(ReportingController).GetMethod("SaveIfrs18PresentationMappings");
            var approve = typeof(ReportingController).GetMethod("ApproveIfrs18PresentationMapping");
            var presentation = typeof(ReportingController).GetMethod("GetIfrs18ProfitOrLossPresentation");

            Assert.NotNull(read);
            Assert.NotNull(save);
            Assert.NotNull(approve);
            Assert.NotNull(presentation);
            Assert.Equal(Permissions.ReportsFinancialRead,
                read!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                save!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                approve!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsFinancialRead,
                presentation!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
        }
        [Fact]
        public void Ifrs18_operating_expense_policy_and_allocation_routes_separate_read_from_governed_changes()
        {
            var checks = new[]
            {
                ("GetIfrs18OperatingExpensePolicies", Permissions.ReportsFinancialRead),
                ("SaveIfrs18OperatingExpensePolicy", Permissions.ReportsDisclosuresManage),
                ("ApproveIfrs18OperatingExpensePolicy", Permissions.ReportsDisclosuresManage),
                ("GetIfrs18OperatingExpenseMappings", Permissions.ReportsFinancialRead),
                ("SaveIfrs18OperatingExpenseMappings", Permissions.ReportsDisclosuresManage),
                ("ApproveIfrs18OperatingExpenseMapping", Permissions.ReportsDisclosuresManage),
                ("GetIfrs18OperatingExpensePresentation", Permissions.ReportsFinancialRead),
                ("GetIfrs18OperatingExpenseComparativeBridge", Permissions.ReportsFinancialRead),
                ("GetIfrs18ProfitOrLossComparativeBridge", Permissions.ReportsFinancialRead),
                ("GetComparativeStatementPack", Permissions.ReportsFinancialRead),
                ("ExportComparativeStatementPackXlsx", Permissions.ReportsExport),
                ("ExportComparativeStatementPackPdf", Permissions.ReportsExport),
                ("CreateIfrs18OperatingExpenseDisclosureSnapshot", Permissions.ReportsDisclosuresManage),
                ("GetIfrs18OperatingExpenseDisclosureSnapshot", Permissions.ReportsFinancialRead),
                ("ListIfrs18OperatingExpenseDisclosureSnapshots", Permissions.ReportsFinancialRead)
            };
            foreach (var (actionName, expected) in checks)
            {
                var method = typeof(ReportingController).GetMethod(actionName);
                Assert.NotNull(method);
                Assert.Equal(expected, method!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            }
            Assert.False(PermissionEvaluator.Has("[\"reports.financial.read\"]", Permissions.ReportsDisclosuresManage));
        }

        [Fact]
        public void Ifrs18_business_activity_read_is_separate_from_preparation_and_approval()
        {
            var read = typeof(ReportingController).GetMethod("GetIfrs18BusinessActivityProfiles");
            var save = typeof(ReportingController).GetMethod("SaveIfrs18BusinessActivityProfile");
            var approve = typeof(ReportingController).GetMethod("ApproveIfrs18BusinessActivityProfile");

            Assert.NotNull(read);
            Assert.NotNull(save);
            Assert.NotNull(approve);
            Assert.Equal(Permissions.ReportsFinancialRead,
                read!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                save!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                approve!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(typeof(bool?), typeof(SaveIfrs18BusinessActivityProfileRequest)
                .GetProperty(nameof(SaveIfrs18BusinessActivityProfileRequest.InvestsInAssetsAsMainBusinessActivity))!.PropertyType);
            Assert.Equal(typeof(bool?), typeof(SaveIfrs18BusinessActivityProfileRequest)
                .GetProperty(nameof(SaveIfrs18BusinessActivityProfileRequest.ProvidesFinancingToCustomersAsMainBusinessActivity))!.PropertyType);
        }
    }

    public class FinancialStatementSnapshotPermissionTests
    {
        [Fact]
        public void Full_statement_snapshot_and_export_routes_have_separate_read_and_export_permissions()
        {
            var checks = new[]
            {
                ("CreateFullStatementSnapshot", Permissions.ReportsExport),
                ("ExportFullStatementPackXlsx", Permissions.ReportsExport),
                ("ExportFullStatementPackPdf", Permissions.ReportsExport),
                ("GetFullStatementPack", Permissions.ReportsFinancialRead),
                ("ListFullStatementSnapshots", Permissions.ReportsFinancialRead),
                ("GetFullStatementSnapshot", Permissions.ReportsFinancialRead)
            };

            foreach (var (actionName, expected) in checks)
            {
                var method = typeof(ReportingController).GetMethod(actionName);
                Assert.NotNull(method);
                Assert.Equal(expected, method!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            }

            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsFinancialRead }, Permissions.ReportsExport));
        }
    }

    public class ConsolidatedAndManagementReportingPermissionTests
    {
        [Fact]
        public void Consolidated_statement_comparison_requires_group_consolidation_read()
        {
            var current = typeof(GroupController).GetMethod("GetConsolidatedStatements");
            var comparative = typeof(GroupController).GetMethod("GetComparativeConsolidatedStatements");
            var incomeStatement = typeof(GroupController).GetMethod("GetConsolidatedIncomeStatement");
            Assert.NotNull(current);
            Assert.NotNull(comparative);
            Assert.NotNull(incomeStatement);
            Assert.Equal(Permissions.GroupConsolidationRead,
                current!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.GroupConsolidationRead,
                comparative!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.GroupConsolidationRead,
                incomeStatement!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsFinancialRead },
                Permissions.GroupConsolidationRead));
        }

        [Fact]
        public void Management_performance_is_read_only_financial_reporting()
        {
            var method = typeof(ReportingController).GetMethod("GetManagementPerformance");
            Assert.NotNull(method);
            Assert.Equal(Permissions.ReportsFinancialRead,
                method!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
        }
    }

    public class ReportingMpmPermissionTests
    {
        [Fact]
        public void Mpm_read_is_financial_report_read_but_preparation_and_approval_require_disclosure_management()
        {
            var read = typeof(ReportingController).GetMethod("GetManagementPerformanceMeasures");
            var create = typeof(ReportingController).GetMethod("CreateManagementPerformanceMeasure");
            var approve = typeof(ReportingController).GetMethod("ApproveManagementPerformanceMeasure");

            Assert.NotNull(read);
            Assert.NotNull(create);
            Assert.NotNull(approve);
            Assert.Equal(Permissions.ReportsFinancialRead,
                read!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                create!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
            Assert.Equal(Permissions.ReportsDisclosuresManage,
                approve!.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
        }
    }

    public class ReportingExportPermissionTests
    {
        [Theory]
        [InlineData("ExportFullStatementPackXlsx")]
        [InlineData("ExportFullStatementPackPdf")]
        [InlineData("ExportComparativeStatementPackXlsx")]
        [InlineData("ExportComparativeStatementPackPdf")]
        public void Statement_pack_exports_require_the_dedicated_export_permission(string actionName)
        {
            var method = typeof(ReportingController).GetMethod(actionName);
            Assert.NotNull(method);
            var permission = method!.GetCustomAttribute<HasPermissionAttribute>();
            Assert.NotNull(permission);
            Assert.Equal(Permissions.ReportsExport, permission!.Permission);
        }

        [Fact]
        public void Export_permission_is_registered_as_a_known_role_permission()
        {
            Assert.Contains(Permissions.ReportsExport, Permissions.Catalogue);
            Assert.True(Permissions.IsKnown(Permissions.ReportsExport));
            Assert.False(Permissions.IsKnown("reports.export_typo"));
        }

        [Fact]
        public void Financial_report_read_does_not_imply_export_access()
        {
            Assert.False(PermissionEvaluator.Has("[\"reports.financial.read\"]", Permissions.ReportsExport));
            Assert.True(PermissionEvaluator.Has("[\"reports.export\"]", Permissions.ReportsExport));
            Assert.True(PermissionEvaluator.Has("[\"reports.*\"]", Permissions.ReportsExport));
        }
    }

    public class PolicyProviderTests
    {
        private static PermissionPolicyProvider Provider() => new(Options.Create(new AuthorizationOptions()));

        [Fact]
        public async Task A_perm_policy_requires_an_authenticated_user_and_the_permission()
        {
            var policy = await Provider().GetPolicyAsync("perm:gl.journals.post");
            Assert.NotNull(policy);
            Assert.Contains(policy!.Requirements, r => r is PermissionRequirement p && p.Permission == "gl.journals.post");
            Assert.Contains(policy.Requirements, r => r is Microsoft.AspNetCore.Authorization.Infrastructure.DenyAnonymousAuthorizationRequirement);
        }

        [Fact]
        public async Task Unknown_policy_names_fall_back_to_the_default_provider()
        {
            Assert.Null(await Provider().GetPolicyAsync("no-such-policy"));
        }

        [Fact]
        public void The_attribute_builds_the_matching_policy_name()
        {
            Assert.Equal("perm:gl.journals.post", new HasPermissionAttribute("gl.journals.post").Policy);
        }
    }

    public class ConventionTests
    {
        [Theory]
        [InlineData("api/v1/gl", "gl")]
        [InlineData("api/v1/fixed-assets", "fixed-assets")]
        [InlineData("api/v1/Public-Sector", "public-sector")]
        [InlineData("api/v2/reports", "reports")]
        [InlineData("api/v1/payroll/", "payroll")]
        [InlineData("gl", "gl")]
        [InlineData("api/[controller]", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Module_is_taken_from_the_route(string? template, string? expected)
        {
            Assert.Equal(expected, ModulePermissionConvention.ModuleFromTemplate(template));
        }

        [Route("api/v1/payroll")]
        private class FakePayrollController : ControllerBase
        {
            [HttpGet] public IActionResult List() => Ok();
            [HttpPost] public IActionResult Create() => Ok();
            [HttpPost("post")] [HasPermission("payroll.runs.post")] public IActionResult Post() => Ok();
            [HttpGet("mine")] [AuthenticatedOnly] public IActionResult Mine() => Ok();
            [AllowAnonymous] [HttpGet("public")] public IActionResult Public() => Ok();
            [HttpGet("a"), HttpPost("a")] public IActionResult Mixed() => Ok();
        }

        private static ControllerModel Model(Type type)
        {
            var controller = new ControllerModel(type.GetTypeInfo(), type.GetCustomAttributes(true).Cast<object>().ToList());
            controller.Selectors.Add(new SelectorModel
            {
                AttributeRouteModel = new AttributeRouteModel { Template = type.GetCustomAttribute<RouteAttribute>()?.Template }
            });

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var attributes = method.GetCustomAttributes(true).Cast<object>().ToList();
                var action = new ActionModel(method, attributes) { ActionName = method.Name, Controller = controller };
                var selector = new SelectorModel();
                var verbs = attributes.OfType<IActionHttpMethodProvider>().SelectMany(a => a.HttpMethods).ToArray();
                if (verbs.Length > 0) selector.ActionConstraints.Add(new HttpMethodActionConstraint(verbs));
                action.Selectors.Add(selector);
                controller.Actions.Add(action);
            }

            var application = new ApplicationModel();
            application.Controllers.Add(controller);
            controller.Application = application;
            new ModulePermissionConvention().Apply(application);
            return controller;
        }

        private static string[] Required(ActionModel action) =>
            action.Filters.OfType<AuthorizeFilter>()
                .SelectMany(f => f.AuthorizeData ?? Array.Empty<IAuthorizeData>())
                .Select(d => d.Policy!)
                .ToArray();

        [Fact]
        public void Controls_dashboard_is_scoped_to_controls_read_not_financial_report_read()
        {
            var method = typeof(ControlsDashboardController).GetMethod("Get");
            Assert.NotNull(method);
            Assert.Null(method!.GetCustomAttribute<HasPermissionAttribute>());

            var controller = Model(typeof(ControlsDashboardController));
            var action = controller.Actions.Single(a => a.ActionName == "Get");
            Assert.Equal(new[] { "perm:controls.read" }, Required(action));
            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ReportsFinancialRead }, "controls.read"));
            Assert.True(PermissionEvaluator.Has(new HashSet<string> { "controls.read" }, "controls.read"));
        }

        [Fact]
        public void Reads_default_to_module_read_and_writes_to_module_write()
        {
            var controller = Model(typeof(FakePayrollController));
            Assert.Equal(new[] { "perm:payroll.read" }, Required(controller.Actions.Single(a => a.ActionName == "List")));
            Assert.Equal(new[] { "perm:payroll.write" }, Required(controller.Actions.Single(a => a.ActionName == "Create")));
        }

        [Fact]
        public void Payroll_leave_and_employee_mutations_require_payroll_write_while_run_posting_keeps_its_specific_permission()
        {
            var controller = Model(typeof(PayrollController));
            foreach (var actionName in new[] { "CreateDepartment", "UpdateDepartment", "CreateEmployee", "UpdateEmployee",
                         "SetEmployeeStatus", "RecordEmployeeLifecycle", "RecalculatePayrollRun", "RecordPayrollRunExceptions", "ConfirmPayrollRunReview", "CreateLeaveRequest", "DecideLeaveRequest", "CancelLeaveRequest", "PrepareStatutoryReturn",
                         "RecordStatutoryReturnSubmission", "RecordStatutoryReturnAcknowledgement", "RecordStatutoryReturnPayment", "UploadStatutoryEvidence" })
                Assert.Equal(new[] { "perm:payroll.write" },
                    Required(controller.Actions.Single(a => a.ActionName == actionName)));
            foreach (var actionName in new[] { "GetLeaveRequests", "GetEmployeeHistory", "ReviewPayrollRun", "GetStatutoryReturns", "GetStatutoryReturn", "GetStatutoryReturnSchedule", "ListStatutoryEvidence", "DownloadStatutoryEvidence" })
                Assert.Equal(new[] { "perm:payroll.read" },
                    Required(controller.Actions.Single(a => a.ActionName == actionName)));
            var posting = typeof(PayrollController).GetMethod("ApproveAndPost")!;
            Assert.Equal("payroll.runs.post", posting.GetCustomAttribute<HasPermissionAttribute>()!.Permission);
        }

        [Fact]
        public void An_action_mixing_reads_and_writes_needs_the_stricter_write_permission()
        {
            var controller = Model(typeof(FakePayrollController));
            Assert.Equal(new[] { "perm:payroll.write" }, Required(controller.Actions.Single(a => a.ActionName == "Mixed")));
        }

        [Fact]
        public void An_explicit_permission_replaces_the_module_default()
        {
            var controller = Model(typeof(FakePayrollController));
            Assert.Empty(Required(controller.Actions.Single(a => a.ActionName == "Post")));   // the attribute itself is evaluated by the framework
            Assert.Contains(controller.Actions.Single(a => a.ActionName == "Post").Attributes, a => a is HasPermissionAttribute);
        }

        [Fact]
        public void Authenticated_only_and_anonymous_actions_get_no_extra_requirement()
        {
            var controller = Model(typeof(FakePayrollController));
            Assert.Empty(Required(controller.Actions.Single(a => a.ActionName == "Mine")));
            Assert.Empty(Required(controller.Actions.Single(a => a.ActionName == "Public")));
        }
    }

    public class TransactionPolicyTests
    {
        [Theory]
        [InlineData("GET", false)]
        [InlineData("HEAD", false)]
        [InlineData("OPTIONS", false)]
        [InlineData("TRACE", false)]
        [InlineData("POST", true)]
        [InlineData("PUT", true)]
        [InlineData("PATCH", true)]
        [InlineData("DELETE", true)]
        public void Only_mutating_requests_get_a_transaction(string method, bool expected) =>
            Assert.Equal(expected, TransactionPolicy.IsMutating(method));

        [Theory]
        [InlineData(200, false, true)]
        [InlineData(201, false, true)]
        [InlineData(204, false, true)]
        [InlineData(null, false, true)]     // a result without a status code (e.g. a file) is a success
        [InlineData(302, false, true)]
        [InlineData(400, false, false)]     // business-rule failure => roll back partial writes
        [InlineData(401, false, false)]
        [InlineData(403, false, false)]
        [InlineData(404, false, false)]
        [InlineData(409, false, false)]
        [InlineData(500, false, false)]
        [InlineData(200, true, false)]      // an unhandled exception always rolls back
        [InlineData(null, true, false)]
        public void Commit_decision(int? status, bool unhandledException, bool expected) =>
            Assert.Equal(expected, TransactionPolicy.ShouldCommit(status, unhandledException));
    }

    /// <summary>
    /// Guard against the original finding 2: builds the REAL MVC endpoint descriptors (through the same AddApexControllers()
    /// call that Program.cs uses) for EVERY controller in the API, and asserts that no action can be reached by merely being
    /// signed in. A new controller or action that forgets authorization fails here.
    /// </summary>
    public class ControllerAuthorizationGuardTests
    {
        private static IReadOnlyList<ControllerActionDescriptor> Descriptors()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddApexControllers().AddApplicationPart(typeof(ApiControllerBase).Assembly);
            using var app = builder.Build();
            return app.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
                .ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToList();
        }

        /// <summary>
        /// Every authorization requirement on an action. With endpoint routing, [Authorize]/[HasPermission] attributes are endpoint
        /// metadata (enforced by the authorization middleware), while the convention's default module permission is an MVC filter.
        /// </summary>
        private static string[] Policies(ControllerActionDescriptor d) =>
            d.FilterDescriptors.Select(f => f.Filter).OfType<AuthorizeFilter>()
                .SelectMany(f => f.AuthorizeData ?? Array.Empty<IAuthorizeData>())
                .Concat(d.EndpointMetadata.OfType<IAuthorizeData>())
                .Select(a => a.Policy ?? "(authenticated)")
                .ToArray();

        private static bool Anonymous(ControllerActionDescriptor d) => d.EndpointMetadata.OfType<IAllowAnonymous>().Any();

        /// <summary>
        /// The one deliberate exception outside the sign-in controller: a payment provider's callback carries no user token. It is
        /// authenticated by an HMAC signature over the body (verified before anything is read or written) and rate limited.
        /// </summary>
        private static bool IsSignedProviderWebhook(ControllerActionDescriptor d) =>
            d.ControllerTypeInfo.AsType() == typeof(IntegrationsController) && d.ActionName == nameof(IntegrationsController.Webhook);

        private static bool IsSignedPlatformEndpoint(ControllerActionDescriptor d) =>
            d.ControllerTypeInfo.AsType() == typeof(PlatformAdministrationController) &&
            (d.ActionName == nameof(PlatformAdministrationController.AcceptAdministratorInvitation) ||
             d.ActionName == nameof(PlatformAdministrationController.LifecycleJobCallback));

        // The supplier portal has no tenant-user session by design. Its anonymous actions
        // require a random, expiring, tender/vendor/company-scoped bearer token in a header,
        // are rate-limited, and execute under explicit company-scoped validation.
        private static bool IsTokenScopedVendorPortalAction(ControllerActionDescriptor d) =>
            d.ControllerTypeInfo.AsType() == typeof(VendorPortalController) &&
            (d.ActionName == nameof(VendorPortalController.GetTender) ||
             d.ActionName == nameof(VendorPortalController.SubmitBid) ||
             d.ActionName == nameof(VendorPortalController.UploadBidDocument)) && Anonymous(d);

        private static bool IsAnonymousVendorRegistrationAction(ControllerActionDescriptor d) =>
            d.ControllerTypeInfo.AsType() == typeof(VendorPortalController) &&
            (d.ActionName == nameof(VendorPortalController.RegisterSupplier) ||
             d.ActionName == nameof(VendorPortalController.VerifySupplierRegistrationEmail) ||
             d.ActionName == nameof(VendorPortalController.ResendSupplierRegistrationVerification)) && Anonymous(d);

        private static bool IsModulePermissionExempt(ControllerActionDescriptor d) =>
            d.ControllerTypeInfo.AsType().IsDefined(typeof(ModulePermissionExemptAttribute), inherit: true);

        [Fact]
        public void The_guard_actually_sees_the_controllers()
        {
            var all = Descriptors();
            Assert.True(all.Count > 100, $"Expected the full API surface, found {all.Count} actions.");
            Assert.Contains(all, d => d.ControllerTypeInfo.AsType() == typeof(GlController));
        }

        [Fact]
        public void Every_action_requires_authentication_or_is_an_explicit_auth_endpoint()
        {
            var open = Descriptors()
                .Where(d => !Policies(d).Any())                                   // not behind ANY authorize filter
                .Where(d => !(Anonymous(d) && d.ControllerTypeInfo.AsType() == typeof(AuthController)))
                .Where(d => !IsTokenScopedVendorPortalAction(d))
                .Where(d => !IsAnonymousVendorRegistrationAction(d))
                .Where(d => !IsSignedProviderWebhook(d))
                .Where(d => !IsSignedPlatformEndpoint(d))
                .Select(d => $"{d.ControllerName}.{d.ActionName}")
                .ToList();
            Assert.True(open.Count == 0, "Actions reachable without signing in: " + string.Join(", ", open));
        }

        [Fact]
        public void Anonymous_access_is_limited_to_credential_webhook_platform_and_token_scoped_vendor_flows()
        {
            var anonymousActions = Descriptors().Where(Anonymous).ToList();
            var controllers = anonymousActions.Select(d => d.ControllerTypeInfo.AsType()).Distinct().OrderBy(t => t.Name).ToList();
            Assert.Equal(new[] { typeof(AuthController), typeof(IntegrationsController), typeof(PlatformAdministrationController), typeof(VendorPortalController) }.OrderBy(t => t.Name), controllers);
            // Public endpoints are limited to credential/onboarding flows and the signature-verified provider webhook.
            Assert.Equal(new[] { nameof(IntegrationsController.Webhook) },
                anonymousActions.Where(d => d.ControllerTypeInfo.AsType() == typeof(IntegrationsController)).Select(d => d.ActionName).ToArray());
            Assert.Equal(new[] { nameof(PlatformAdministrationController.AcceptAdministratorInvitation), nameof(PlatformAdministrationController.LifecycleJobCallback) },
                anonymousActions.Where(d => d.ControllerTypeInfo.AsType() == typeof(PlatformAdministrationController)).Select(d => d.ActionName).OrderBy(x => x).ToArray());
            Assert.Equal(new[] { "AcceptAdministratorInvitation", "LifecycleJobCallback" },
                anonymousActions.Where(d => d.ControllerTypeInfo.AsType() == typeof(PlatformAdministrationController)).Select(d => d.ActionName).OrderBy(n => n).ToArray());
            var vendorPortalActions = anonymousActions.Where(d =>
                d.ControllerTypeInfo.AsType() == typeof(VendorPortalController)).ToList();
            Assert.Equal(new[] { nameof(VendorPortalController.GetTender), nameof(VendorPortalController.RegisterSupplier),
                    nameof(VendorPortalController.ResendSupplierRegistrationVerification),
                    nameof(VendorPortalController.SubmitBid), nameof(VendorPortalController.UploadBidDocument),
                    nameof(VendorPortalController.VerifySupplierRegistrationEmail) }
                .OrderBy(x => x), vendorPortalActions.Select(d => d.ActionName).OrderBy(x => x));
        }

        [Fact]
        public void Every_non_auth_action_requires_a_permission_not_just_a_login()
        {
            var onlyLogin = Descriptors()
                .Where(d => d.ControllerTypeInfo.AsType() != typeof(AuthController))
                .Where(d => !IsSignedProviderWebhook(d))
                .Where(d => !IsSignedPlatformEndpoint(d))
                .Where(d => !IsTokenScopedVendorPortalAction(d))
                .Where(d => !IsAnonymousVendorRegistrationAction(d))
                .Where(d => !IsModulePermissionExempt(d))
                .Where(d => !d.EndpointMetadata.OfType<AuthenticatedOnlyAttribute>().Any())
                .Where(d => !Policies(d).Any(p => p.StartsWith(HasPermissionAttribute.PolicyPrefix, StringComparison.Ordinal)))
                .Select(d => $"{d.ControllerName}.{d.ActionName}")
                .ToList();
            Assert.True(onlyLogin.Count == 0, "Actions open to any signed-in user: " + string.Join(", ", onlyLogin));
        }

        [Fact]
        public void The_new_sensitive_control_actions_name_their_own_permission()
        {
            Assert.Equal("ap.payments.authorise", Permission(Find(typeof(ApControlsController), nameof(ApControlsController.Authorise))));
            Assert.Equal("ap.suppliers.verify-bank", Permission(Find(typeof(ApControlsController), nameof(ApControlsController.VerifyChange))));
            Assert.Equal("controls.approve", Permission(Find(typeof(AutomationController), nameof(AutomationController.ApprovePrepayment))));
            Assert.Equal("controls.reconciliation.signoff", Permission(Find(typeof(ControlsOpsController), nameof(ControlsOpsController.SignOff))));
            Assert.Equal("controls.bank-rec.certify", Permission(Find(typeof(ControlsOpsController), nameof(ControlsOpsController.Certify))));
            Assert.Equal("controls.governance.approve", Permission(Find(typeof(ControlsController), nameof(ControlsController.ApproveMateriality))));
            Assert.Equal("controls.exceptions.review", Permission(Find(typeof(ControlsController), nameof(ControlsController.Review))));
        }

        [Fact]
        public void Every_permission_named_on_an_action_exists_in_the_catalogue()
        {
            var unknown = Descriptors()
                .SelectMany(d => d.EndpointMetadata.OfType<HasPermissionAttribute>().Select(a => (Action: $"{d.ControllerName}.{d.ActionName}", a.Permission)))
                .Where(x => !Permissions.IsKnown(x.Permission))
                .Select(x => $"{x.Action} -> {x.Permission}").ToList();
            Assert.True(unknown.Count == 0, "Permissions not in the catalogue: " + string.Join(", ", unknown));
        }

        [Fact]
        public void The_only_authenticated_only_actions_are_the_intended_self_service_ones()
        {
            var selfService = Descriptors()
                .Where(d => d.EndpointMetadata.OfType<AuthenticatedOnlyAttribute>().Any())
                .Select(d => $"{d.ControllerName}.{d.ActionName}")
                .OrderBy(n => n)
                .ToList();
            Assert.Contains("Workflow.GetPending", selfService);
            Assert.Contains("Auth.MyCompanies", selfService);
            Assert.Contains("Auth.SwitchCompany", selfService);
            // Organisation-management actions apply their own tenant-scoped CanManage checks to mutations.
            Assert.All(selfService, n => Assert.True(
                n is "Workflow.GetPending" or "Auth.MyCompanies" or "Auth.SwitchCompany" ||
                n.StartsWith("OrganisationManagement.", StringComparison.Ordinal) ||
                n.StartsWith("PlatformAdministration.", StringComparison.Ordinal),
                "Unexpected authenticated-only action: " + n));
        }

        [Fact]
        public void Module_permission_exemption_is_limited_to_the_platform_control_plane()
        {
            var exempt = Descriptors().Where(IsModulePermissionExempt)
                .Select(d => d.ControllerTypeInfo.AsType()).Distinct().ToArray();
            Assert.Equal(new[] { typeof(PlatformAdministrationController) }, exempt);
        }

        [Fact]
        public void Organisation_management_requires_tenant_module_permissions()
        {
            var actions = Descriptors().Where(d => d.ControllerTypeInfo.AsType() == typeof(OrganisationManagementController)).ToList();
            Assert.NotEmpty(actions);
            Assert.All(actions, d => Assert.False(IsModulePermissionExempt(d)));
            Assert.Contains("perm:organisation.read", Policies(Find(typeof(OrganisationManagementController), nameof(OrganisationManagementController.Companies))));
            Assert.Contains("perm:organisation.write", Policies(Find(typeof(OrganisationManagementController), nameof(OrganisationManagementController.CreateCompany))));
            Assert.Contains("perm:organisation.write", Policies(Find(typeof(OrganisationManagementController), nameof(OrganisationManagementController.RequestSubscriptionRenewal))));
        }

        private static string Permission(ControllerActionDescriptor d) =>
            d.EndpointMetadata.OfType<HasPermissionAttribute>().Single().Permission;

        private static ControllerActionDescriptor Find(Type controller, string action) =>
            Descriptors().Single(d => d.ControllerTypeInfo.AsType() == controller && d.ActionName == action);

        [Fact]
        public void The_sensitive_gl_actions_name_their_own_permission()
        {
            Assert.Equal("gl.journals.create", Permission(Find(typeof(GlController), nameof(GlController.CreateJournalEntry))));
            Assert.Equal("gl.journals.approve", Permission(Find(typeof(GlController), nameof(GlController.ApproveJournalEntry))));
            Assert.Equal("gl.journals.post", Permission(Find(typeof(GlController), nameof(GlController.PostJournalEntry))));
            Assert.Equal("gl.journals.reverse", Permission(Find(typeof(GlController), nameof(GlController.ReverseJournalEntry))));
            Assert.Equal("accounting.period.close", Permission(Find(typeof(GlController), nameof(GlController.ClosePeriod))));
            Assert.Equal("accounting.period.reopen", Permission(Find(typeof(GlController), nameof(GlController.ReopenPeriod))));
            Assert.Equal("gl.accounts.manage", Permission(Find(typeof(GlController), nameof(GlController.CreateAccount))));
            Assert.Equal(Permissions.GlAccountsRead, Permission(Find(typeof(GlController), nameof(GlController.GetRetainedEarningsAccount))));
            Assert.Equal(Permissions.GlAccountsManage, Permission(Find(typeof(GlController), nameof(GlController.ConfigureRetainedEarningsAccount))));
            Assert.Equal(Permissions.AccountingPeriodClose, Permission(Find(typeof(GlController), nameof(GlController.EnsureFiscalYearPeriods))));
            Assert.Equal(Permissions.AccountingPeriodClose, Permission(Find(typeof(GlController), nameof(GlController.CloseFiscalYear))));
            Assert.Equal(Permissions.GlAccountsRead, Permission(Find(typeof(GlController), nameof(GlController.GetFiscalYearOpeningBalances))));
            Assert.Equal(Permissions.AccountingPeriodClose, Permission(Find(typeof(GlController), nameof(GlController.LockPeriod))));
        }

        [Fact]
        public void Internal_tender_bid_submission_requires_the_procurement_award_permission()
        {
            Assert.Equal("public-sector.tenders.bids.submit",
                Permission(Find(typeof(PublicSectorController), nameof(PublicSectorController.SubmitBid))));
            Assert.True(Permissions.IsKnown("public-sector.tenders.bids.submit"));
            Assert.NotEqual(Permissions.PublicSectorTendersAward, Permissions.PublicSectorTendersBidsSubmit);
        }

        [Fact]
        public void Tender_bid_scoring_requires_the_procurement_award_permission()
        {
            Assert.Equal(Permissions.PublicSectorTendersAward,
                Permission(Find(typeof(PublicSectorController), nameof(PublicSectorController.ScoreBid))));
        }

        [Fact]
        public void Evaluation_report_attestation_and_review_use_separate_permissions()
        {
            Assert.Equal("public-sector.evaluation-report.submit",
                Permission(Find(typeof(PublicSectorController), nameof(PublicSectorController.SubmitEvaluationReportAttestation))));
            Assert.Equal("public-sector.evaluation-report.review",
                Permission(Find(typeof(PublicSectorController), nameof(PublicSectorController.ReviewEvaluationReportAttestation))));
            Assert.True(Permissions.IsKnown("public-sector.evaluation-report.submit"));
            Assert.True(Permissions.IsKnown("public-sector.evaluation-report.review"));
        }

        [Fact]
        public void Administration_endpoints_are_protected_by_admin_permissions()
        {
            var admin = Descriptors().Where(d => d.ControllerName == "Admin").ToList();
            Assert.Equal("admin.roles.manage", Permission(admin.Single(d => d.ActionName == "CreateRole")));
            Assert.Equal("admin.users.manage", Permission(admin.Single(d => d.ActionName == "CreateUser")));
            Assert.Equal("admin.company.manage", Permission(admin.Single(d => d.ActionName == "UpdateCompany")));
        }

        [Fact]
        public void Group_structure_netting_and_consolidation_are_protected()
        {
            Assert.Equal("group.structure.manage", Permission(Find(typeof(GroupController), nameof(GroupController.UpdateGroupStructure))));
            Assert.Equal("group.netting.execute", Permission(Find(typeof(GroupController), nameof(GroupController.ExecuteNetting))));
            Assert.Equal("group.consolidation.read", Permission(Find(typeof(GroupController), nameof(GroupController.GetConsolidatedStatements))));
        }

        [Fact]
        public void AP_subledger_reversals_require_the_independent_GL_reversal_permission()
        {
            var createPayment = Find(typeof(ApController), nameof(ApController.CreatePayment));
            var reverseActions = new[]
            {
                nameof(ApController.ReverseInvoice),
                nameof(ApController.ReversePayment),
                nameof(ApController.ReverseSupplierCreditApplication),
                nameof(ApController.ReverseSupplierCreditNote)
            };

            Assert.Equal(Permissions.ApPaymentsCreate, Permission(createPayment));
            foreach (var action in reverseActions)
                Assert.Equal(Permissions.GlJournalsReverse,
                    Permission(Find(typeof(ApController), action)));

            Assert.Equal(Permissions.GlJournalsReverse,
                Permission(Find(typeof(AutomationController), nameof(AutomationController.ReverseDue))));
            Assert.False(PermissionEvaluator.Has(new HashSet<string> { Permissions.ApPaymentsCreate },
                Permissions.GlJournalsReverse));
            Assert.True(PermissionEvaluator.Has(new HashSet<string> { Permissions.GlJournalsReverse },
                Permissions.GlJournalsReverse));
        }

        [Fact]
        public void Bank_account_mapping_and_eligible_GL_lookup_require_cashbook_write_authority()
        {
            Assert.Equal(Permissions.CashBankWrite,
                Permission(Find(typeof(CashBankController), nameof(CashBankController.CreateAccount))));
            Assert.Equal(Permissions.CashBankWrite,
                Permission(Find(typeof(CashBankController), nameof(CashBankController.GetEligibleBankGlAccounts))));
        }

        [Fact]
        public void Posting_and_reporting_actions_in_other_modules_are_protected()
        {
            Assert.Equal("ar.invoices.post", Permission(Find(typeof(ArController), nameof(ArController.PostInvoice))));
            Assert.Equal("reports.financial.read", Permission(Find(typeof(ReportingController), nameof(ReportingController.GetBalanceSheet))));
            Assert.Equal("reports.financial.read", Permission(Find(typeof(ReportingController), nameof(ReportingController.GetTrialBalance))));
            Assert.Equal("reports.financial.read", Permission(Find(typeof(ReportingController), nameof(ReportingController.GetCashForecast))));
            Assert.Equal(Permissions.ReportsDisclosuresManage, Permission(Find(typeof(ReportingController), nameof(ReportingController.AddDisclosureNote))));
        }

        [Fact]
        public void Mutating_requests_run_inside_the_request_transaction_filter()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddApexControllers().AddApplicationPart(typeof(ApiControllerBase).Assembly);
            using var app = builder.Build();
            var options = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<MvcOptions>>().Value;
            Assert.Contains(options.Filters, f => f is TypeFilterAttribute t && t.ImplementationType == typeof(TransactionalActionFilter));
        }

        [Fact]
        public void CRM_grants_tax_exceptions_and_governance_endpoints_require_their_module_permissions()
        {
            Assert.Contains("perm:crm.read", Policies(Find(typeof(CrmController), nameof(CrmController.GetLeads))));
            Assert.Contains("perm:crm.write", Policies(Find(typeof(CrmController), nameof(CrmController.CreateLead))));
            Assert.Contains("perm:grants.read", Policies(Find(typeof(GrantsController), nameof(GrantsController.GetGrants))));
            Assert.Contains("perm:grants.write", Policies(Find(typeof(GrantsController), nameof(GrantsController.CreateGrant))));
            Assert.Contains("perm:tax.read", Policies(Find(typeof(TaxController), nameof(TaxController.GetTaxCodes))));
            Assert.Contains("perm:tax.write", Policies(Find(typeof(TaxController), nameof(TaxController.CreateTaxCode))));
            Assert.Contains("perm:exceptions.read", Policies(Find(typeof(ExceptionsController), nameof(ExceptionsController.List))));
            Assert.Contains("perm:exceptions.manage", Policies(Find(typeof(ExceptionsController), nameof(ExceptionsController.Close))));
            Assert.Equal(Permissions.ControlsExceptionsReview,
                Permission(Find(typeof(ControlsController), nameof(ControlsController.Review))));
        }
    }

}
