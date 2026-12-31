using System.Text.Json;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateWorkflowRequest(string RequestType, Guid ReferenceId, string ReferenceTable, Guid CurrentApproverId, string? Notes);
    public record CreateApprovalChainRequest(string Name, string EntityType, decimal AmountThreshold, Guid? FundCentreId, List<ChainTierRequest> Tiers);
    public record ChainTierRequest(int TierOrder, Guid ApproverRoleId, int SlaHours);
    public record SubmitForApprovalRequest(string EntityType, Guid ReferenceId, string ReferenceTable, decimal Amount, Guid? FundCentreId);
    public record DecideWithChainRequest(bool Approved, string? Comments);

    [Route("api/v1/workflow")]
    public class WorkflowController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ApprovalChainService _chains;

        public WorkflowController(ApexErpDbContext db, ApprovalChainService chains)
        {
            _db = db;
            _chains = chains;
        }

        /// <summary>The caller's own pending approvals -- available to every signed-in user.</summary>
        [HttpGet("pending")]
        [AuthenticatedOnly]
        public async Task<IActionResult> GetPending()
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == UserId && u.CompanyId == CompanyId && u.IsActive);
            if (user == null) return Forbid();

            var roleChainIds = _db.ApprovalChainTiers
                .Where(t => t.ApproverRoleId == user.RoleId &&
                    _db.ApprovalChains.Any(chain => chain.Id == t.ApprovalChainId && chain.CompanyId == CompanyId))
                .Select(t => t.ApprovalChainId);

            var pending = await _db.WorkflowRequests
                .Where(w => w.CompanyId == CompanyId && w.Status == WorkflowStatus.Pending &&
                    (w.CurrentApproverId == UserId ||
                     (w.ApprovalChainId.HasValue && roleChainIds.Contains(w.ApprovalChainId.Value) &&
                      _db.ApprovalChainTiers.Any(t => t.ApprovalChainId == w.ApprovalChainId.Value &&
                          t.TierOrder == w.CurrentTier && t.ApproverRoleId == user.RoleId) &&
                      !_db.WorkflowApprovals.Any(a => a.CompanyId == CompanyId &&
                          a.WorkflowRequestId == w.Id && a.ApproverId == UserId))))
                .OrderBy(w => w.CreatedAt)
                .ToListAsync();
            return Ok(pending);
        }

        [HttpPost]
        public async Task<IActionResult> Create(CreateWorkflowRequest req)
        {
            if (req.CurrentApproverId == UserId)
                return BadRequest(new { error = "You cannot assign an approval request to yourself." });
            // The tenant filter scopes this lookup to the caller's company, so only a colleague can be named.
            if (!await _db.Users.AnyAsync(u => u.Id == req.CurrentApproverId && u.IsActive))
                return BadRequest(new { error = "The approver was not found in your company." });

            var wf = new WorkflowRequest
            {
                CompanyId = CompanyId,
                RequestType = req.RequestType,
                ReferenceId = req.ReferenceId,
                ReferenceTable = req.ReferenceTable,
                SubmittedBy = UserId,
                CurrentApproverId = req.CurrentApproverId,
                Notes = req.Notes,
                Status = WorkflowStatus.Pending
            };
            _db.WorkflowRequests.Add(wf);
            await _db.SaveChangesAsync();
            return Ok(wf);
        }

        /// <summary>Decides a simple (single-approver) request. Only the assigned approver may decide it, never its
        /// submitter, and only while it is still pending.</summary>
        [HttpPost("{id}/decide")]
        [HasPermission(Permissions.WorkflowDecide)]
        public async Task<IActionResult> Decide(Guid id, [FromBody] bool approve)
        {
            var wf = await _db.WorkflowRequests.FirstOrDefaultAsync(w => w.Id == id && w.CompanyId == CompanyId);
            if (wf == null) return NotFound();
            if (wf.Status != WorkflowStatus.Pending)
                return BadRequest(new { error = "This request has already been decided." });
            if (wf.SubmittedBy == UserId)
                return BadRequest(new { error = "You submitted this request, so someone else must decide it." });
            if (wf.CurrentApproverId != UserId)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "This request is assigned to a different approver." });
            wf.Status = approve ? WorkflowStatus.Approved : WorkflowStatus.Rejected;
            await _db.SaveChangesAsync();
            return Ok(wf);
        }

        // ---- Multi-tier approval chains (PRD Module 16, applied generically) ----

        [HttpGet("chains")]
        public async Task<IActionResult> GetChains() => Ok(await _db.ApprovalChains.Include(c => c.Tiers).Where(c => c.CompanyId == CompanyId).ToListAsync());

        [HttpPost("chains")]
        public async Task<IActionResult> CreateChain(CreateApprovalChainRequest req)
        {
            try
            {
                var chain = await _chains.CreateChainAsync(CompanyId, req.Name, req.EntityType, req.AmountThreshold, req.FundCentreId,
                    req.Tiers.Select(t => (t.TierOrder, t.ApproverRoleId, t.SlaHours)).ToList());
                return Ok(chain);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("submit-for-approval")]
        public async Task<IActionResult> SubmitForApproval(SubmitForApprovalRequest req) =>
            Ok(await _chains.SubmitForApprovalAsync(CompanyId, req.EntityType, req.ReferenceId, req.ReferenceTable, UserId, req.Amount, req.FundCentreId));

        [HttpPost("{id}/decide-tier")]
        [HasPermission(Permissions.WorkflowDecide)]
        public async Task<IActionResult> DecideTier(Guid id, DecideWithChainRequest req)
        {
            try
            {
                var wf = await _chains.DecideAsync(CompanyId, id, UserId, req.Approved, req.Comments);
                return Ok(wf);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("overdue")]
        public async Task<IActionResult> GetOverdue() => Ok(await _chains.GetOverdueRequestsAsync(CompanyId));
    }

    public record SetUserActiveRequest(bool IsActive);

    [Route("api/v1/admin")]
    public class AdminController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly GovernanceService _gov;
        private readonly AuditService _audit;
        private readonly AuthService _auth;

        public AdminController(ApexErpDbContext db, GovernanceService gov, AuditService audit, AuthService auth)
        {
            _db = db;
            _gov = gov;
            _audit = audit;
            _auth = auth;
        }

        [HttpGet("roles")]
        public async Task<IActionResult> GetRoles() => Ok(await _db.Roles.Where(r => r.CompanyId == CompanyId).ToListAsync());

        /// <summary>Creates a role. Roles are the unit of access control, so this is itself a protected action and a
        /// caller can never hand out a permission they do not hold themselves (no privilege escalation).</summary>
        [HttpPost("roles")]
        [HasPermission(Permissions.AdminRolesManage)]
        public async Task<IActionResult> CreateRole([FromBody] Role role)
        {
            if (string.IsNullOrWhiteSpace(role.Name))
                return BadRequest(new { error = "A role name is required." });

            var requested = PermissionEvaluator.Parse(role.PermissionsJson).ToList();
            if (requested.Count == 0)
                return BadRequest(new { error = "Choose at least one permission for the role." });

            var unknown = requested.Where(r => !Permissions.IsKnown(r)).ToList();
            if (unknown.Count > 0)
                return BadRequest(new { error = $"Unknown permission(s): {string.Join(", ", unknown)}." });

            var notGrantable = PermissionEvaluator.NotGrantable(GrantedPermissions, requested);
            if (notGrantable.Count > 0)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { error = $"You cannot grant permissions you do not hold yourself: {string.Join(", ", notGrantable)}." });

            var name = role.Name.Trim();
            if (await _db.Roles.AnyAsync(r => r.CompanyId == CompanyId && r.Name == name))
                return Conflict(new { error = $"A role named '{name}' already exists." });

            // Segregation of duties (spec 7.3): a role that combines incompatible permissions is refused unless the creator
            // records why in the X-Accept-SoD-Risk header; that justification goes into the audit trail.
            var conflicts = await _gov.DetectConflictsAsync(CompanyId, requested);
            var acceptance = Request.Headers["X-Accept-SoD-Risk"].ToString();
            if (conflicts.Count > 0 && acceptance.Trim().Length < 15)
                return BadRequest(new
                {
                    error = "This role combines permissions that should be held by different people.",
                    conflicts,
                    howToProceed = "If this is a deliberate, compensated exception, resend with an X-Accept-SoD-Risk header explaining why (at least 15 characters)."
                });

            var created = new Role
            {
                CompanyId = CompanyId,
                Name = name,
                IsSystemRole = false,
                PermissionsJson = JsonSerializer.Serialize(requested.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            };
            _db.Roles.Add(created);
            if (conflicts.Count > 0)
                _audit.Record(CompanyId, UserId, "Role.SoDRiskAccepted", "Admin", nameof(Role), created.Id, null, new { name, conflicts, justification = acceptance.Trim() });
            await _db.SaveChangesAsync();
            return Ok(created);
        }

        /// <summary>The permission keys that can be put in a role (for the role editor).</summary>
        [HttpGet("permissions")]
        public IActionResult GetPermissionCatalogue() => Ok(new
        {
            all = Permissions.All,
            explicitPermissions = Permissions.Catalogue,
            moduleDefaults = Permissions.Modules.SelectMany(m => new[] { m + ".read", m + ".write" })
        });

        [HttpGet("users")]
        public async Task<IActionResult> GetUsers() =>
            Ok(await _db.Users.Where(u => u.CompanyId == CompanyId)
                .Select(u => new { u.Id, u.Email, u.FirstName, u.LastName, u.RoleId, u.IsActive, u.LastLogin, u.TotpEnabled, u.LockedUntil, u.FailedLoginCount })
                .ToListAsync());

        /// <summary>Clears a lockout after sign-in failures. Audited.</summary>
        [HttpPost("users/{id:guid}/unlock")]
        [HasPermission(Permissions.AdminUsersManage)]
        public async Task<IActionResult> UnlockUser(Guid id)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id && u.CompanyId == CompanyId);
            if (user == null) return NotFound();
            user.FailedLoginCount = 0; user.LockedUntil = null;
            _audit.Record(CompanyId, UserId, "User.Unlocked", "Admin", nameof(User), user.Id, null, new { user.Email });
            await _db.SaveChangesAsync();
            return Ok(new { unlocked = true });
        }

        /// <summary>Deactivating a user also ends every session they have (their refresh tokens are revoked).</summary>
        [HttpPost("users/{id:guid}/active")]
        [HasPermission(Permissions.AdminUsersManage)]
        public async Task<IActionResult> SetUserActive(Guid id, [FromBody] SetUserActiveRequest req)
        {
            if (id == UserId && !req.IsActive) return BadRequest(new { error = "You cannot deactivate your own account." });
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id && u.CompanyId == CompanyId);
            if (user == null) return NotFound();
            user.IsActive = req.IsActive;
            _audit.Record(CompanyId, UserId, req.IsActive ? "User.Activated" : "User.Deactivated", "Admin", nameof(User), user.Id, null, new { user.Email });
            await _db.SaveChangesAsync();
            if (!req.IsActive) await _auth.RevokeAllForUserAsync(user.Id, "user deactivated");
            return Ok(new { isActive = user.IsActive });
        }

        [HttpPost("users")]
        [HasPermission(Permissions.AdminUsersManage)]
        public async Task<IActionResult> CreateUser([FromBody] CreateUserRequest req)
        {
            var email = (req.Email ?? string.Empty).Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
                return BadRequest(new { error = "A valid e-mail address is required." });

            var passwordProblem = PasswordPolicy.Validate(req.Password, email);
            if (passwordProblem != null) return BadRequest(new { error = passwordProblem });

            // The role must belong to THIS company (the tenant filter guarantees it) ...
            var role = await _db.Roles.FirstOrDefaultAsync(r => r.Id == req.RoleId && r.CompanyId == CompanyId);
            if (role == null) return BadRequest(new { error = "The selected role was not found in your company." });

            // ... and may not carry more power than the person creating the user.
            var notGrantable = PermissionEvaluator.NotGrantable(GrantedPermissions, PermissionEvaluator.Parse(role.PermissionsJson));
            if (notGrantable.Count > 0)
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { error = "You cannot assign a role that carries permissions you do not hold yourself." });

            // E-mail addresses are unique across the whole system (sign-in looks users up by e-mail alone).
            using (_db.CrossTenantScope())   // uniqueness is checked across every company on purpose
            {
                if (await _db.Users.IgnoreQueryFilters().AnyAsync(u => u.Email == email))
                    return Conflict(new { error = "A user with this e-mail address already exists." });
            }

            var user = new User
            {
                CompanyId = CompanyId,
                Email = email,
                PasswordHash = AuthService.HashPassword(req.Password),
                RoleId = role.Id,
                FirstName = req.FirstName,
                LastName = req.LastName,
                IsActive = true
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync();
            return Ok(new { user.Id, user.Email, user.FirstName, user.LastName });
        }

        [HttpGet("company")]
        public async Task<IActionResult> GetCompany() => Ok(await _db.Companies.FirstOrDefaultAsync(c => c.Id == CompanyId));

        [HttpPut("company")]
        [HasPermission(Permissions.AdminCompanyManage)]
        public async Task<IActionResult> UpdateCompany([FromBody] Company update, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(update.Name))
                return BadRequest(new { error = "A company name is required." });
            var baseCurrency = JournalValidator.NormaliseCurrency(update.BaseCurrency);
            var functionalCurrency = JournalValidator.NormaliseCurrency(update.FunctionalCurrency);
            if (baseCurrency is null || functionalCurrency is null)
                return BadRequest(new { error = "Base and functional currencies must be three-letter currency codes." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == CompanyId, token);
                if (company == null) return NotFound();

                // Currency is the IAS 21 measurement basis for posted base amounts. The same
                // lock is held by posting before it reads company configuration.
                var currencyChanged = !string.Equals(company.BaseCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(company.FunctionalCurrency, functionalCurrency, StringComparison.OrdinalIgnoreCase);
                if (currencyChanged && await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(_db, CompanyId, token))
                    return BadRequest(new { error = "The base and functional currency cannot be changed once financial source records or journal entries exist." });

                var before = new { company.Name, company.BaseCurrency, company.FunctionalCurrency };
                company.Name = update.Name.Trim();
                company.RegistrationNo = update.RegistrationNo;
                company.VatNo = update.VatNo;
                company.Address = update.Address;
                company.Sector = update.Sector;
                company.LogoUrl = update.LogoUrl;
                company.BaseCurrency = baseCurrency;
                company.FunctionalCurrency = functionalCurrency;
                _audit.Record(CompanyId, UserId, "Company.ConfigurationUpdated", "Organisation",
                    nameof(Company), company.Id, before,
                    new { company.Name, company.BaseCurrency, company.FunctionalCurrency });
                await _db.SaveChangesAsync(token);
                return Ok(company);
            }, ct);
        }
    }

    public record CreateUserRequest(string Email, string Password, string FirstName, string LastName, Guid RoleId);
}
