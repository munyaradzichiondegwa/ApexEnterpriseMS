using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.API.Authorization;
using ApexERP.API.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

[Route("api/v1/organisation")]
[Authorize]
public sealed class OrganisationManagementController : ApiControllerBase
{
    private readonly ApexErpDbContext _db;
    private readonly IEmailDeliveryService _email;
    private readonly AuditService _audit;
    public OrganisationManagementController(ApexErpDbContext db, IEmailDeliveryService email, AuditService audit)
    { _db = db; _email = email; _audit = audit; }

    private Guid TenantId => Guid.TryParse(User.FindFirst("tenant_id")?.Value, out var id)
        ? id : throw new UnauthorizedAccessException("Missing tenant context.");

    private bool CanManage => GrantedPermissions.Contains("*") ||
        GrantedPermissions.Contains("organisation.write") ||
        GrantedPermissions.Contains("settings.write") ||
        string.Equals(User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value, "Administrator", StringComparison.OrdinalIgnoreCase);

    private IActionResult? DenyManagement() => CanManage ? null : Forbid();


    [HttpGet("subscription")]
    [AuthenticatedOnly]
    public async Task<IActionResult> Subscription(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant self-service: view subscription and usage");
        var sub = await _db.TenantSubscriptions.Where(x => x.TenantId == TenantId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (sub is null) return NotFound();
        var plan = await _db.SubscriptionPlans.SingleOrDefaultAsync(x => x.Id == sub.PlanId, ct);
        var companies = await _db.Companies.IgnoreQueryFilters().CountAsync(x => x.TenantId == TenantId && x.IsActive, ct);
        var seats = await _db.CompanyMemberships.IgnoreQueryFilters()
            .Join(_db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == TenantId), m => m.CompanyId, x => x.Id, (m,x) => new { m.UserId, m.IsActive })
            .Where(x => x.IsActive).Select(x => x.UserId).Distinct().CountAsync(ct);
        var pendingPlan = sub.PendingPlanId.HasValue
            ? await _db.SubscriptionPlans.AsNoTracking().Where(x => x.Id == sub.PendingPlanId.Value)
                .Select(x => new { x.Id, x.Code, x.Name }).SingleOrDefaultAsync(ct)
            : null;
        return Ok(new { subscriptionId = sub.Id, status = sub.Status, plan = plan == null ? null : new {
            plan.Code, plan.Name, plan.MaxSeats, plan.MaxCompanies, plan.ModuleCodesJson, plan.MonthlyPrice, plan.Currency },
            trialEndsAt = sub.TrialEndsAt, currentPeriodEndsAt = sub.CurrentPeriodEndsAt,
            suspendedAt = sub.SuspendedAt, cancelledAt = sub.CancelledAt,
            pendingPlan,
            pendingPlanEffectiveAt = sub.PendingPlanEffectiveAt,
            pendingSeatOverride = sub.PendingSeatOverride,
            pendingCompanyOverride = sub.PendingCompanyOverride,
            usage = new { seats, companyCount = companies },
            limits = new { seats = sub.SeatOverride > 0 ? sub.SeatOverride : plan?.MaxSeats,
                companies = sub.CompanyOverride > 0 ? sub.CompanyOverride : plan?.MaxCompanies } });
    }

    [HttpGet("subscription/plans")]
    [AuthenticatedOnly]
    public async Task<IActionResult> AvailablePlans(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant self-service: list available plans");
        return Ok(await _db.SubscriptionPlans.AsNoTracking().Where(x => x.IsActive && x.IsPubliclyAvailable)
            .OrderBy(x => x.MonthlyPrice).Select(x => new { x.Id, x.Code, x.Name, x.Description,
                x.MaxSeats, x.MaxCompanies, x.ModuleCodesJson, x.MonthlyPrice, x.Currency }).ToListAsync(ct));
    }

    [HttpPost("subscription/renewal-request")]
    public async Task<IActionResult> RequestSubscriptionRenewal(CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        var idempotencyKey = Request.Headers["Idempotency-Key"].ToString().Trim();
        if (!IsValidRenewalIdempotencyKey(idempotencyKey))
            return BadRequest(new { error = "A valid Idempotency-Key header (8-128 letters, digits, or - _ . :) is required." });

        using var scope = _db.SystemAccessScope("tenant self-service: request subscription renewal");
        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(TenantId, "subscription-commercial", ct);
        var existingRequest = await _db.TenantLifecycleJobs.AsNoTracking().SingleOrDefaultAsync(
            x => x.TenantId == TenantId && x.JobType == "Renewal" && x.IdempotencyKey == idempotencyKey, ct);
        if (existingRequest is not null)
            return Accepted(new { requestId = existingRequest.Id, status = existingRequest.Status, replayed = true });

        var sub = await _db.TenantSubscriptions.Where(x => x.TenantId == TenantId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (sub is null) return NotFound();
        if (sub.Status == "Cancelled")
            return Conflict(new { error = "A cancelled subscription must be reactivated by the platform administrator." });
        var pending = await _db.TenantLifecycleJobs.AnyAsync(x => x.TenantId == TenantId &&
            x.JobType == "Renewal" && (x.Status == "Queued" || x.Status == "AwaitingProvider" ||
                x.Status == "Dispatching" || x.Status == "Dispatched" || x.Status == "Running"), ct);
        if (pending) return Conflict(new { error = "A renewal request is already pending under a different idempotency key." });

        var job = new TenantLifecycleJob
        {
            TenantId = TenantId, JobType = "Renewal", RequestedBy = UserId.ToString(),
            Status = "AwaitingProvider", IdempotencyKey = idempotencyKey
        };
        _db.TenantLifecycleJobs.Add(job);
        _db.PlatformAuditEvents.Add(new PlatformAuditEvent
        {
            ActorUserId = UserId, TenantId = TenantId,
            Action = "subscription.renewal.requested", TargetType = "TenantLifecycleJob",
            TargetId = job.Id.ToString(), Outcome = "Succeeded",
            DetailsJson = System.Text.Json.JsonSerializer.Serialize(new { job.IdempotencyKey })
        });
        await _db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Accepted(new { requestId = job.Id, status = job.Status, replayed = false });
    }

    public static bool IsValidRenewalIdempotencyKey(string? value) =>
        value is { Length: >= 8 and <= 128 } &&
        value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':');

    [HttpGet("companies")]
    public async Task<IActionResult> Companies(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list legal entities");
        var rows = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == TenantId)
            .OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.RegistrationNo, x.BaseCurrency, x.FunctionalCurrency,
                x.FiscalYearStartMonth, x.Timezone, x.Sector, x.ParentCompanyId, x.OwnershipPercentage,
                x.IsPublicSectorEntity, x.AccountingBasis, x.ZimbabweTaxpayerTin, x.IsActive })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("companies")]
    public async Task<IActionResult> CreateCompany([FromBody] CreateLegalCompanyRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        var name = request.Name?.Trim();
        var requestedBaseCurrency = string.IsNullOrWhiteSpace(request.Currency)
            ? null : request.Currency.Trim().ToUpperInvariant();
        var requestedFunctionalCurrency = string.IsNullOrWhiteSpace(request.FunctionalCurrency)
            ? null : request.FunctionalCurrency.Trim().ToUpperInvariant();
        var timezone = (request.Timezone ?? "UTC").Trim();
        var sector = string.IsNullOrWhiteSpace(request.Sector) ? null : request.Sector.Trim();
        if (name is null || name.Length is < 2 or > 250 || request.FiscalYearStartMonth is < 1 or > 12)
            return BadRequest(new { error = "A company name (2-250 characters) and valid fiscal year start month (1-12) are required." });
        if (!IsValidTimeZoneId(timezone))
            return BadRequest(new { error = "Enter a recognised IANA time-zone identifier." });
        if (request.RegistrationNo?.Length > 100 || sector?.Length > 80)
            return BadRequest(new { error = "Registration number or sector exceeds the permitted length." });
        if (request.OwnershipPercentage.HasValue && !request.ParentCompanyId.HasValue)
            return BadRequest(new { error = "Ownership percentage can only be set when a parent company is selected." });

        using var scope = _db.SystemAccessScope("tenant administration: create legal entity");
        await using var capacityTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(TenantId, "company-limit", ct);
        var sub = await _db.TenantSubscriptions.Where(x => x.TenantId == TenantId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (sub is null || sub.Status is not ("Active" or "Trial") ||
            (sub.TrialEndsAt.HasValue && sub.TrialEndsAt.Value <= DateTime.UtcNow) ||
            (sub.CurrentPeriodEndsAt.HasValue && sub.CurrentPeriodEndsAt.Value <= DateTime.UtcNow))
            return StatusCode(402, new { error = "The tenant subscription is not active." });
        var plan = await _db.SubscriptionPlans.SingleAsync(x => x.Id == sub.PlanId, ct);
        var limit = sub.CompanyOverride > 0 ? sub.CompanyOverride : plan.MaxCompanies;
        var count = await _db.Companies.IgnoreQueryFilters().CountAsync(x => x.TenantId == TenantId && x.IsActive, ct);
        if (count >= limit) return Conflict(new { error = "The subscription company limit has been reached.", limit });

        if (request.OwnershipPercentage.HasValue && (request.OwnershipPercentage < 0 || request.OwnershipPercentage > 100))
            return BadRequest(new { error = "Ownership percentage must be between 0 and 100." });
        if (request.ParentCompanyId.HasValue &&
            !await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == request.ParentCompanyId && x.TenantId == TenantId && x.IsActive, ct))
            return BadRequest(new { error = "The parent company must be an active legal entity in this tenant." });

        var tenantProfileId = await _db.TenantOnboardings.AsNoTracking()
            .Where(x => x.TenantId == TenantId).Select(x => x.DeploymentProfileId).SingleOrDefaultAsync(ct);
        var tenantProfile = tenantProfileId.HasValue
            ? await _db.DeploymentProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tenantProfileId.Value && x.IsActive, ct)
            : null;

        // Deployment profiles are sector/workflow templates, not currency authorities.
        // Default each new legal entity from the authenticated active company; explicit
        // base/functional currency overrides remain independently configurable.
        var currentCompany = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == CompanyId && x.TenantId == TenantId && x.IsActive, ct)
            ?? throw new UnauthorizedAccessException("The active legal-entity context is unavailable.");
        var baseCurrency = requestedBaseCurrency ?? requestedFunctionalCurrency ?? currentCompany.BaseCurrency.Trim().ToUpperInvariant();
        var functionalCurrency = requestedFunctionalCurrency ?? requestedBaseCurrency ?? currentCompany.FunctionalCurrency.Trim().ToUpperInvariant();
        if (!IsThreeLetterCurrencyCode(baseCurrency) || !IsThreeLetterCurrencyCode(functionalCurrency))
            return BadRequest(new { error = "The active legal entity must have valid base and functional currencies, or valid currency overrides must be supplied." });
        var sourceRoles = await _db.Roles.IgnoreQueryFilters().Where(x => x.CompanyId == CompanyId).AsNoTracking().ToListAsync(ct);
        if (sourceRoles.Count == 0) sourceRoles.Add(new Role { CompanyId = CompanyId, Name = "Administrator", IsSystemRole = true, PermissionsJson = System.Text.Json.JsonSerializer.Serialize(new[] { "*" }) });
        var company = new Company
        {
            TenantId = TenantId, Name = name, RegistrationNo = string.IsNullOrWhiteSpace(request.RegistrationNo) ? null : request.RegistrationNo.Trim(),
            BaseCurrency = baseCurrency!,
            FunctionalCurrency = functionalCurrency!,
            FiscalYearStartMonth = request.FiscalYearStartMonth, Timezone = timezone,
            Sector = sector ?? tenantProfile?.Sector,
            ParentCompanyId = request.ParentCompanyId,
            OwnershipPercentage = request.OwnershipPercentage,
            IsPublicSectorEntity = request.IsPublicSectorEntity ?? (tenantProfile?.Sector is "PUBLIC_SECTOR" or "STATE_OWNED")
        };
        _db.Companies.Add(company);
        await _db.SaveChangesAsync(ct);
        var roleMap = new Dictionary<Guid, Guid>();
        foreach (var oldRole in sourceRoles)
        {
            var newRole = new Role { CompanyId = company.Id, Name = oldRole.Name,
                IsSystemRole = oldRole.IsSystemRole, PermissionsJson = oldRole.PermissionsJson };
            _db.Roles.Add(newRole);
            roleMap[oldRole.Id] = newRole.Id;
        }
        await _db.SaveChangesAsync(ct);
        var currentRoleId = Guid.TryParse(User.FindFirst("role_id")?.Value, out var rid) ? rid : sourceRoles.FirstOrDefault(x => x.Name == User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value)?.Id;
        Guid? targetRole = currentRoleId.HasValue && roleMap.TryGetValue(currentRoleId.Value, out var mapped)
            ? mapped : roleMap.Values.Select(x => (Guid?)x).FirstOrDefault();
        if (targetRole == Guid.Empty) targetRole = null;
        _db.CompanyMemberships.Add(new CompanyMembership
        {
            CompanyId = company.Id, UserId = UserId, MembershipRole = "Administrator",
            RoleId = targetRole, IsDefault = false, IsActive = true, ValidFrom = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);
        if (capacityTransaction is not null) await capacityTransaction.CommitAsync(ct);
        return CreatedAtAction(nameof(Companies), new { id = company.Id }, new { company.Id, company.Name });
    }


    [HttpGet("companies/{companyId:guid}/tax-profile")]
    public async Task<IActionResult> GetCompanyTaxProfile(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: view company tax profile");
        var company = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == companyId && x.TenantId == TenantId)
            .Select(x => new { x.Id, x.Name, x.VatNo, x.ZimbabweTaxpayerTin })
            .SingleOrDefaultAsync(ct);
        return company is null ? NotFound() : Ok(company);
    }

    [HttpPut("companies/{companyId:guid}/tax-profile/zimbabwe")]
    public async Task<IActionResult> UpdateZimbabweTaxProfile(
        Guid companyId, [FromBody] UpdateZimbabweTaxProfileRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        var tin = request.ZimbabweTaxpayerTin?.Trim();
        if (!ZimbabweTaxpayerTinValidator.IsValid(tin))
            return BadRequest(new { error = "A non-empty ZIMRA TIN of no more than 40 characters is required." });

        using var scope = _db.SystemAccessScope("tenant administration: update Zimbabwe tax profile");
        var company = await _db.Companies.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct);
        if (company is null) return NotFound();

        var previousTin = company.ZimbabweTaxpayerTin;
        if (!string.Equals(previousTin, tin, StringComparison.Ordinal))
        {
            static string? MaskTin(string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return null;
                var normalized = value.Trim();
                var suffix = normalized.Length <= 4 ? normalized : normalized.Substring(normalized.Length - 4);
                return $"***{suffix}";
            }
            company.ZimbabweTaxpayerTin = tin;
            _audit.Record(company.Id, UserId, "Company.ZimbabweTaxProfileUpdated", "Tax",
                nameof(Company), company.Id,
                new { ZimbabweTaxpayerTin = MaskTin(previousTin) },
                new { ZimbabweTaxpayerTin = MaskTin(tin) });
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { company.Id, company.Name, company.ZimbabweTaxpayerTin });
    }

    [HttpPut("companies/{companyId:guid}/deactivate")]
    public async Task<IActionResult> DeactivateCompany(Guid companyId, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (companyId == CompanyId) return Conflict(new { error = "Switch to another active company before deactivating the current company." });
        using var scope = _db.SystemAccessScope("tenant administration: deactivate legal entity");
        var company = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == companyId && x.TenantId == TenantId, ct);
        if (company is null) return NotFound();
        if (!company.IsActive) return Ok(new { deactivated = true });
        var hasActiveSubsidiaries = await _db.Companies.IgnoreQueryFilters()
            .AnyAsync(x => x.TenantId == TenantId && x.ParentCompanyId == companyId && x.IsActive, ct);
        if (hasActiveSubsidiaries)
            return Conflict(new { error = "Reassign or deactivate active subsidiary companies before deactivating this parent company." });
        var activeCount = await _db.Companies.IgnoreQueryFilters().CountAsync(x => x.TenantId == TenantId && x.IsActive, ct);
        if (activeCount <= 1) return Conflict(new { error = "A tenant must retain at least one active legal company." });
        company.IsActive = false;
        var memberships = await _db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.CompanyId == companyId && x.IsActive).ToListAsync(ct);
        foreach (var membership in memberships) { membership.IsActive = false; membership.ValidTo = DateTime.UtcNow; }
        await _db.SaveChangesAsync(ct);
        return Ok(new { deactivated = true, companyId });
    }


    [HttpGet("companies/{companyId:guid}/roles")]
    public async Task<IActionResult> CompanyRoles(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list company roles");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        return Ok(await _db.Roles.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.IsSystemRole }).ToListAsync(ct));
    }

    [HttpGet("jurisdiction-catalogue")]
    public async Task<IActionResult> JurisdictionCatalogue(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant configuration: list country defaults");
        return Ok(await _db.JurisdictionProfiles.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.CountryName)
            .Select(x => new { x.CountryCode, x.CountryName, x.DefaultCurrency, x.DefaultTimeZone, x.DefaultReportingFramework }).ToListAsync(ct));
    }

    [HttpGet("onboarding")]
    public async Task<IActionResult> Onboarding(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant onboarding: read wizard state");
        var row = await _db.TenantOnboardings.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == TenantId, ct);
        if (row is null) return NotFound();
        return Ok(new { row.Status, row.CompletedStepsJson, row.DeploymentProfileId, row.AppliedDeploymentProfileVersion, row.AppliedDeploymentProfileConfigurationSha256, row.AppliedDeploymentProfileAt, row.CompletedAt, row.BlockedReason });
    }

    [HttpGet("companies/{companyId:guid}/branches")]
    public async Task<IActionResult> Branches(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list branches");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var rows = await _db.OrganisationalBranches.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId).OrderBy(x => x.Code).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("companies/{companyId:guid}/branches")]
    public async Task<IActionResult> CreateBranch(Guid companyId, [FromBody] CreateBranchRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) ||
            request.Code.Trim().Length > 40 || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Branch code (maximum 40 characters) and name (maximum 200 characters) are required." });
        using var scope = _db.SystemAccessScope("tenant administration: create branch");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var branchCode = request.Code.Trim().ToUpperInvariant();
        if (await _db.OrganisationalBranches.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Code == branchCode, ct))
            return Conflict(new { error = "A branch with this code already exists in the company." });
        if (request.ParentBranchId.HasValue &&
            !await _db.OrganisationalBranches.IgnoreQueryFilters().AnyAsync(x => x.Id == request.ParentBranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Parent branch must belong to the same company." });
        var branch = new OrganisationalBranch { CompanyId = companyId, Code = branchCode, Name = request.Name.Trim(), ParentBranchId = request.ParentBranchId };
        _db.OrganisationalBranches.Add(branch);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Branches), new { companyId }, new { branch.Id, branch.Code, branch.Name });
    }

    [HttpPut("companies/{companyId:guid}/branches/{branchId:guid}")]
    public async Task<IActionResult> UpdateBranch(Guid companyId, Guid branchId, [FromBody] UpdateBranchRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) ||
            request.Code.Trim().Length > 40 || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Branch code (maximum 40 characters) and name (maximum 200 characters) are required." });
        using var scope = _db.SystemAccessScope("tenant administration: update branch");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var branch = await _db.OrganisationalBranches.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == branchId && x.CompanyId == companyId, ct);
        if (branch is null) return NotFound();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await _db.OrganisationalBranches.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id != branchId && x.Code == code, ct))
            return Conflict(new { error = "A branch with this code already exists in the company." });
        if (request.ParentBranchId == branchId) return BadRequest(new { error = "A branch cannot be its own parent." });
        if (request.ParentBranchId.HasValue)
        {
            var seen = new HashSet<Guid> { branchId };
            var cursor = request.ParentBranchId;
            while (cursor.HasValue)
            {
                if (!seen.Add(cursor.Value)) return BadRequest(new { error = "The parent selection would create a circular branch hierarchy." });
                var parent = await _db.OrganisationalBranches.IgnoreQueryFilters()
                    .SingleOrDefaultAsync(x => x.Id == cursor.Value && x.CompanyId == companyId && x.IsActive, ct);
                if (parent is null) return BadRequest(new { error = "Parent branch must be active and belong to the same company." });
                cursor = parent.ParentBranchId;
            }
        }
        branch.Code = code;
        branch.Name = request.Name.Trim();
        branch.ParentBranchId = request.ParentBranchId;
        await _db.SaveChangesAsync(ct);
        return Ok(new { branch.Id, branch.Code, branch.Name, branch.ParentBranchId, branch.IsActive });
    }

    [HttpPut("companies/{companyId:guid}/branches/{branchId:guid}/deactivate")]
    public async Task<IActionResult> DeactivateBranch(Guid companyId, Guid branchId, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: deactivate branch");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var branch = await _db.OrganisationalBranches.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == branchId && x.CompanyId == companyId, ct);
        if (branch is null) return NotFound();
        if (!branch.IsActive) return Ok(new { deactivated = true, branchId });
        var hasChildren = await _db.OrganisationalBranches.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.ParentBranchId == branchId && x.IsActive, ct);
        var hasDepartments = await _db.Departments.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.BranchId == branchId && x.IsActive, ct);
        var hasCostCentres = await _db.CostCentres.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.BranchId == branchId && x.IsActive, ct);
        if (hasChildren || hasDepartments || hasCostCentres)
            return Conflict(new { error = "Reassign or deactivate active child branches, departments and cost centres before deactivating this branch." });
        branch.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok(new { deactivated = true, branchId });
    }

    [HttpGet("companies/{companyId:guid}/segments")]
    public async Task<IActionResult> CompanySegments(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list company segments");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        return Ok(await _db.Segments.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name, x.IsActive }).ToListAsync(ct));
    }

    [HttpGet("companies/{companyId:guid}/employees")]
    public async Task<IActionResult> CompanyEmployees(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list company employees");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        return Ok(await _db.Employees.IgnoreQueryFilters().AsNoTracking().Where(x => x.CompanyId == companyId)
            .OrderBy(x => x.EmployeeNo).Select(x => new { x.Id, x.EmployeeNo, x.FirstName, x.LastName, x.IsActive }).ToListAsync(ct));
    }

    [HttpGet("companies/{companyId:guid}/departments")]
    public async Task<IActionResult> Departments(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list departments");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var rows = await _db.Departments.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Name, x.ManagerId, x.CostCentreId, x.BranchId, x.FundCentreId, x.GrantId, x.IsActive })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("companies/{companyId:guid}/departments")]
    public async Task<IActionResult> CreateDepartment(Guid companyId, [FromBody] CreateDepartmentRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Department name is required and must not exceed 200 characters." });
        using var scope = _db.SystemAccessScope("tenant administration: create department");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var name = request.Name.Trim();
        if (await _db.Departments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Name.ToLower() == name.ToLower(), ct))
            return Conflict(new { error = "A department with this name already exists in the company." });
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must be active and belong to the same company." });
        if (request.CostCentreId.HasValue)
        {
            var cc = await _db.CostCentres.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == request.CostCentreId && x.CompanyId == companyId && x.IsActive, ct);
            if (cc is null) return BadRequest(new { error = "Cost centre must be active and belong to the same company." });
            if (cc.BranchId.HasValue && cc.BranchId != request.BranchId)
                return BadRequest(new { error = "The department branch must match the selected cost centre branch." });
        }
        if (request.ManagerId.HasValue && !await _db.Employees.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.ManagerId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Department manager must be an active employee of the same company." });
        var department = new Department { CompanyId = companyId, Name = name, BranchId = request.BranchId,
            CostCentreId = request.CostCentreId, ManagerId = request.ManagerId };
        _db.Departments.Add(department);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(Departments), new { companyId }, new { department.Id, department.Name });
    }

    [HttpPut("companies/{companyId:guid}/departments/{departmentId:guid}")]
    public async Task<IActionResult> UpdateDepartment(Guid companyId, Guid departmentId, [FromBody] UpdateDepartmentRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Department name is required and must not exceed 200 characters." });
        using var scope = _db.SystemAccessScope("tenant administration: update department");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var department = await _db.Departments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == departmentId && x.CompanyId == companyId, ct);
        if (department is null) return NotFound();
        var name = request.Name.Trim();
        if (await _db.Departments.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id != departmentId && x.Name.ToLower() == name.ToLower(), ct))
            return Conflict(new { error = "A department with this name already exists in the company." });
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must be active and belong to the same company." });
        if (request.CostCentreId.HasValue)
        {
            var cc = await _db.CostCentres.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == request.CostCentreId && x.CompanyId == companyId && x.IsActive, ct);
            if (cc is null) return BadRequest(new { error = "Cost centre must be active and belong to the same company." });
            if (cc.BranchId.HasValue && cc.BranchId != request.BranchId)
                return BadRequest(new { error = "The department branch must match the selected cost centre branch." });
        }
        if (request.ManagerId.HasValue && !await _db.Employees.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.ManagerId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Department manager must be an active employee of the same company." });
        department.Name = name;
        department.BranchId = request.BranchId;
        department.CostCentreId = request.CostCentreId;
        department.ManagerId = request.ClearManager ? null : request.ManagerId ?? department.ManagerId;
        await _db.SaveChangesAsync(ct);
        return Ok(new { department.Id, department.Name, department.BranchId, department.CostCentreId, department.ManagerId, department.IsActive });
    }

    [HttpPut("companies/{companyId:guid}/departments/{departmentId:guid}/deactivate")]
    public async Task<IActionResult> DeactivateDepartment(Guid companyId, Guid departmentId, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: deactivate department");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var department = await _db.Departments.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == departmentId && x.CompanyId == companyId, ct);
        if (department is null) return NotFound();
        if (!department.IsActive) return Ok(new { deactivated = true, departmentId });
        if (await _db.Employees.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.DepartmentId == departmentId && x.IsActive, ct))
            return Conflict(new { error = "Reassign or deactivate active employees before deactivating this department." });
        department.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok(new { deactivated = true, departmentId });
    }

    [HttpGet("companies/{companyId:guid}/cost-centres")]
    public async Task<IActionResult> CostCentres(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list cost centres");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var rows = await _db.CostCentres.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CompanyId == companyId).OrderBy(x => x.Code)
            .Select(x => new { x.Id, x.Code, x.Name, x.ParentId, x.BranchId, x.SegmentId, x.IsActive })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("companies/{companyId:guid}/cost-centres")]
    public async Task<IActionResult> CreateCostCentre(Guid companyId, [FromBody] CreateCostCentreRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) ||
            request.Code.Trim().Length > 40 || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Cost-centre code (maximum 40 characters) and name (maximum 200 characters) are required." });
        using var scope = _db.SystemAccessScope("tenant administration: create cost centre");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await _db.CostCentres.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Code == code, ct))
            return Conflict(new { error = "A cost centre with this code already exists in the company." });
        if (request.ParentId.HasValue)
        {
            var parent = await _db.CostCentres.IgnoreQueryFilters()
                .SingleOrDefaultAsync(x => x.Id == request.ParentId && x.CompanyId == companyId && x.IsActive, ct);
            if (parent is null) return BadRequest(new { error = "Parent cost centre must be active and belong to the same company." });
            if (parent.BranchId != request.BranchId)
                return BadRequest(new { error = "A child cost centre must use the same branch assignment as its parent." });
        }
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must be active and belong to the same company." });
        if (request.SegmentId.HasValue && !await _db.Segments.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.SegmentId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Segment must be active and belong to the same company." });
        var costCentre = new CostCentre { CompanyId = companyId, Code = code, Name = request.Name.Trim(),
            ParentId = request.ParentId, BranchId = request.BranchId, SegmentId = request.SegmentId };
        _db.CostCentres.Add(costCentre);
        await _db.SaveChangesAsync(ct);
        return CreatedAtAction(nameof(CostCentres), new { companyId }, new { costCentre.Id, costCentre.Code, costCentre.Name });
    }

    [HttpPut("companies/{companyId:guid}/cost-centres/{costCentreId:guid}")]
    public async Task<IActionResult> UpdateCostCentre(Guid companyId, Guid costCentreId, [FromBody] UpdateCostCentreRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) ||
            request.Code.Trim().Length > 40 || request.Name.Trim().Length > 200)
            return BadRequest(new { error = "Cost-centre code (maximum 40 characters) and name (maximum 200 characters) are required." });
        using var scope = _db.SystemAccessScope("tenant administration: update cost centre");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var centre = await _db.CostCentres.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == costCentreId && x.CompanyId == companyId, ct);
        if (centre is null) return NotFound();
        var code = request.Code.Trim().ToUpperInvariant();
        if (await _db.CostCentres.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == companyId && x.Id != costCentreId && x.Code == code, ct))
            return Conflict(new { error = "A cost centre with this code already exists in the company." });
        if (request.ParentId == costCentreId) return BadRequest(new { error = "A cost centre cannot be its own parent." });
        if (request.ParentId.HasValue)
        {
            var seen = new HashSet<Guid> { costCentreId };
            var cursor = request.ParentId;
            while (cursor.HasValue)
            {
                if (!seen.Add(cursor.Value)) return BadRequest(new { error = "The parent selection would create a circular cost-centre hierarchy." });
                var parent = await _db.CostCentres.IgnoreQueryFilters()
                    .SingleOrDefaultAsync(x => x.Id == cursor.Value && x.CompanyId == companyId && x.IsActive, ct);
                if (parent is null) return BadRequest(new { error = "Parent cost centre must be active and belong to the same company." });
                cursor = parent.ParentId;
            }
        }
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must be active and belong to the same company." });
        if (request.SegmentId.HasValue && !await _db.Segments.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == request.SegmentId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Segment must be active and belong to the same company." });
        if (request.ParentId.HasValue)
        {
            var parentBranch = await _db.CostCentres.IgnoreQueryFilters().Where(x => x.Id == request.ParentId && x.CompanyId == companyId)
                .Select(x => x.BranchId).SingleAsync(ct);
            if (parentBranch != request.BranchId)
                return BadRequest(new { error = "A child cost centre must use the same branch assignment as its parent." });
        }
        var hasMismatchedActiveChildren = await _db.CostCentres.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.ParentId == costCentreId && x.IsActive && x.BranchId != request.BranchId, ct);
        var hasMismatchedActiveDepartments = await _db.Departments.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.CostCentreId == costCentreId && x.IsActive && x.BranchId != request.BranchId, ct);
        if (hasMismatchedActiveChildren || hasMismatchedActiveDepartments)
            return Conflict(new { error = "Reassign active child cost centres and departments before changing this cost centre's branch." });
        centre.Code = code; centre.Name = request.Name.Trim(); centre.ParentId = request.ParentId;
        centre.BranchId = request.BranchId; centre.SegmentId = request.ClearSegment ? null : request.SegmentId ?? centre.SegmentId;
        await _db.SaveChangesAsync(ct);
        return Ok(new { centre.Id, centre.Code, centre.Name, centre.ParentId, centre.BranchId, centre.SegmentId, centre.IsActive });
    }

    [HttpPut("companies/{companyId:guid}/cost-centres/{costCentreId:guid}/deactivate")]
    public async Task<IActionResult> DeactivateCostCentre(Guid companyId, Guid costCentreId, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: deactivate cost centre");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var centre = await _db.CostCentres.IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Id == costCentreId && x.CompanyId == companyId, ct);
        if (centre is null) return NotFound();
        if (!centre.IsActive) return Ok(new { deactivated = true, costCentreId });
        var hasChildren = await _db.CostCentres.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.ParentId == costCentreId && x.IsActive, ct);
        var hasDepartments = await _db.Departments.IgnoreQueryFilters()
            .AnyAsync(x => x.CompanyId == companyId && x.CostCentreId == costCentreId && x.IsActive, ct);
        if (hasChildren || hasDepartments)
            return Conflict(new { error = "Reassign or deactivate active child cost centres and departments before deactivating this cost centre." });
        centre.IsActive = false;
        await _db.SaveChangesAsync(ct);
        return Ok(new { deactivated = true, costCentreId });
    }

    [HttpGet("companies/{companyId:guid}/members")]
    public async Task<IActionResult> Members(Guid companyId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant administration: list company memberships");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var rows = await _db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.CompanyId == companyId)
            .Join(_db.Users.IgnoreQueryFilters(), m => m.UserId, u => u.Id,
                (m,u) => new { m.Id, m.UserId, u.Email, u.FirstName, u.LastName, m.MembershipRole, m.RoleId, m.IsDefault, m.IsActive, m.ValidFrom, m.ValidTo })
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpPost("companies/{companyId:guid}/members")]
    public async Task<IActionResult> AddMember(Guid companyId, [FromBody] AddCompanyMemberRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: add company membership");
        await using var capacityTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(TenantId, "seat-limit", ct);
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct)) return NotFound();
        var user = await _db.Users.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == request.UserId && x.IsActive, ct);
        if (user is null) return NotFound(new { error = "User not found." });
        var userTenant = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == user.CompanyId).Select(x => x.TenantId).SingleOrDefaultAsync(ct);
        if (userTenant != TenantId) return BadRequest(new { error = "Membership cannot cross tenant boundaries." });
        var role = await _db.Roles.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == request.RoleId && x.CompanyId == companyId, ct);
        if (role is null) return BadRequest(new { error = "Role must belong to the target company." });
        var existingMembership = await _db.CompanyMemberships.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.CompanyId == companyId && x.UserId == user.Id, ct);
        if (existingMembership?.IsActive == true)
            return Conflict(new { error = "User is already an active member of this company." });

        var sub = await _db.TenantSubscriptions.Where(x => x.TenantId == TenantId).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (sub is null || sub.Status is not ("Active" or "Trial") ||
            (sub.TrialEndsAt.HasValue && sub.TrialEndsAt.Value <= DateTime.UtcNow) ||
            (sub.CurrentPeriodEndsAt.HasValue && sub.CurrentPeriodEndsAt.Value <= DateTime.UtcNow)) return StatusCode(402, new { error = "Subscription is not active." });
        var plan = await _db.SubscriptionPlans.SingleAsync(x => x.Id == sub.PlanId, ct);
        var seatLimit = sub.SeatOverride > 0 ? sub.SeatOverride : plan.MaxSeats;
        var seats = await _db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.IsActive)
            .Join(_db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == TenantId), m => m.CompanyId, c => c.Id, (m,c) => m.UserId)
            .Distinct().CountAsync(ct);
        var pendingSeats = await _db.CompanyUserInvitations.CountAsync(x => x.TenantId == TenantId && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        var pendingAdminSeats = await _db.TenantAdministratorInvitations.CountAsync(x => x.TenantId == TenantId && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        var alreadyHasTenantSeat = await _db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.UserId == user.Id && x.IsActive)
            .Join(_db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == TenantId), m => m.CompanyId, c => c.Id, (m,c) => m.Id)
            .AnyAsync(ct);
        if (seats + pendingSeats + pendingAdminSeats >= seatLimit && !alreadyHasTenantSeat)
            return Conflict(new { error = "The subscription seat limit has been reached.", seatLimit });

        if (existingMembership is null)
            _db.CompanyMemberships.Add(new CompanyMembership { CompanyId = companyId, UserId = user.Id,
                MembershipRole = role.Name, RoleId = role.Id, IsActive = true, IsDefault = false, ValidFrom = DateTime.UtcNow });
        else { existingMembership.MembershipRole = role.Name; existingMembership.RoleId = role.Id;
            existingMembership.IsActive = true; existingMembership.ValidTo = null; existingMembership.ValidFrom = DateTime.UtcNow; }
        await _db.SaveChangesAsync(ct);
        if (capacityTransaction is not null) await capacityTransaction.CommitAsync(ct);
        return Ok(new { added = true, userId = user.Id, companyId, role = role.Name });
    }


    [HttpPost("companies/{companyId:guid}/invitations")]
    public async Task<IActionResult> InviteCompanyUser(Guid companyId, [FromBody] InviteCompanyUserRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        if (string.IsNullOrWhiteSpace(request.Email)) return BadRequest(new { error = "Email is required." });
        using var scope = _db.SystemAccessScope("tenant administration: invite company user");
        await using var capacityTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(TenantId, "seat-limit", ct);
        var company = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == companyId && x.TenantId == TenantId && x.IsActive, ct);
        if (company is null) return NotFound();
        var email = request.Email.Trim().ToLowerInvariant();
        if (await _db.Users.IgnoreQueryFilters().AnyAsync(x => x.Email == email, ct))
            return Conflict(new { error = "This email already has an ApexERP account. Add the existing user through company membership." });
        var role = await _db.Roles.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == request.RoleId && x.CompanyId == companyId, ct);
        if (role is null) return BadRequest(new { error = "Role must belong to the target company." });
        if (await _db.CompanyUserInvitations.AnyAsync(x => x.TenantId == TenantId && x.Email == email && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct))
            return Conflict(new { error = "A pending invitation already exists for this email in the tenant." });

        var subscription = await _db.TenantSubscriptions.Where(x => x.TenantId == TenantId).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (subscription is null || subscription.Status is not ("Active" or "Trial") ||
            (subscription.TrialEndsAt.HasValue && subscription.TrialEndsAt.Value <= DateTime.UtcNow) ||
            (subscription.CurrentPeriodEndsAt.HasValue && subscription.CurrentPeriodEndsAt.Value <= DateTime.UtcNow))
            return StatusCode(402, new { error = "The tenant subscription is inactive." });
        var plan = await _db.SubscriptionPlans.SingleAsync(x => x.Id == subscription.PlanId, ct);
        var seatLimit = subscription.SeatOverride > 0 ? subscription.SeatOverride : plan.MaxSeats;
        var activeSeats = await _db.CompanyMemberships.IgnoreQueryFilters()
            .Join(_db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == TenantId), m => m.CompanyId, x => x.Id, (m,x) => new { m.UserId, m.IsActive })
            .Where(x => x.IsActive).Select(x => x.UserId).Distinct().CountAsync(ct);
        var pendingSeats = await _db.CompanyUserInvitations.CountAsync(x => x.TenantId == TenantId && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        var pendingAdminSeats = await _db.TenantAdministratorInvitations.CountAsync(x => x.TenantId == TenantId && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        if (activeSeats + pendingSeats + pendingAdminSeats >= seatLimit) return Conflict(new { error = "The subscription seat limit has been reached.", seatLimit });

        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
        var invitation = new CompanyUserInvitation { TenantId = TenantId, CompanyId = companyId, RoleId = role.Id,
            Email = email, TokenHash = tokenHash, ExpiresAt = DateTime.UtcNow.AddHours(48), InvitedBy = UserId };
        _db.CompanyUserInvitations.Add(invitation);
        await _db.SaveChangesAsync(ct);
        if (capacityTransaction is not null) await capacityTransaction.CommitAsync(ct);
        var emailSent = false;
        try
        {
            emailSent = await _email.SendAsync(email, "ApexERP company access invitation",
                $"You have been invited to join {company.Name}.\n\nInvitation token: {rawToken}\n\nAccept it through the ApexERP onboarding page within 48 hours.");
        }
        catch { emailSent = false; }
        return Accepted(new { invitationId = invitation.Id, invitationToken = emailSent ? null : rawToken,
            invitationEmailSent = emailSent, invitation.ExpiresAt });
    }

    [HttpPut("members/{membershipId:guid}/deactivate")]
    public async Task<IActionResult> DeactivateMember(Guid membershipId, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: deactivate company membership");
        var membership = await _db.CompanyMemberships.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == membershipId, ct);
        if (membership is null || !await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == membership.CompanyId && x.TenantId == TenantId, ct)) return NotFound();
        if (membership.UserId == UserId) return BadRequest(new { error = "Administrators cannot remove their own membership through this endpoint." });
        if (string.Equals(membership.MembershipRole, "Administrator", StringComparison.OrdinalIgnoreCase))
        {
            var otherAdmins = await _db.CompanyMemberships.IgnoreQueryFilters().CountAsync(x => x.CompanyId == membership.CompanyId && x.IsActive && x.Id != membership.Id && x.MembershipRole == "Administrator", ct);
            if (otherAdmins == 0) return Conflict(new { error = "The last active company administrator cannot be removed." });
        }
        membership.IsActive = false; membership.ValidTo = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { deactivated = true });
    }


    [HttpPut("companies/{companyId:guid}/departments/{departmentId:guid}/branch")]
    public async Task<IActionResult> AssignDepartmentBranch(Guid companyId, Guid departmentId, [FromBody] AssignBranchRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: assign department to branch");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var department = await _db.Departments.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == departmentId && x.CompanyId == companyId, ct);
        if (department is null) return NotFound();
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters().AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must belong to the same company." });
        department.BranchId = request.BranchId;
        await _db.SaveChangesAsync(ct);
        return Ok(new { department.Id, department.BranchId });
    }

    [HttpPut("companies/{companyId:guid}/cost-centres/{costCentreId:guid}/branch")]
    public async Task<IActionResult> AssignCostCentreBranch(Guid companyId, Guid costCentreId, [FromBody] AssignBranchRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        using var scope = _db.SystemAccessScope("tenant administration: assign cost centre to branch");
        if (!await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == companyId && x.TenantId == TenantId, ct)) return NotFound();
        var costCentre = await _db.CostCentres.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == costCentreId && x.CompanyId == companyId, ct);
        if (costCentre is null) return NotFound();
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.IgnoreQueryFilters().AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId && x.IsActive, ct))
            return BadRequest(new { error = "Branch must belong to the same company." });
        costCentre.BranchId = request.BranchId;
        await _db.SaveChangesAsync(ct);
        return Ok(new { costCentre.Id, costCentre.BranchId });
    }

    [HttpGet("jurisdictions")]
    public async Task<IActionResult> Jurisdictions(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant configuration: read jurisdictions");
        return Ok(await _db.TenantJurisdictions.AsNoTracking().Where(x => x.TenantId == TenantId).ToListAsync(ct));
    }

    public static bool IsThreeLetterCurrencyCode(string? value) =>
        value is { Length: 3 } && value.All(char.IsAsciiLetter);

    public static bool IsValidTimeZoneId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(value);
            return true;
        }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
    }

    [HttpPut("jurisdictions")]
    public async Task<IActionResult> ConfigureJurisdiction([FromBody] ConfigureJurisdictionRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        var countryCode = request.CountryCode?.Trim().ToUpperInvariant();
        var functionalCurrency = request.FunctionalCurrency?.Trim().ToUpperInvariant();
        var baseCurrency = request.BaseCurrency?.Trim().ToUpperInvariant();
        var reportingFramework = request.ReportingFramework?.Trim();
        var timezone = request.Timezone?.Trim();
        if (countryCode is not { Length: 2 } || !countryCode.All(char.IsAsciiLetter) ||
            !IsThreeLetterCurrencyCode(functionalCurrency) ||
            (baseCurrency is not null && !IsThreeLetterCurrencyCode(baseCurrency)) ||
            string.IsNullOrWhiteSpace(reportingFramework) || reportingFramework.Length > 40 ||
            request.FiscalYearStartMonth is < 1 or > 12 ||
            (!string.IsNullOrEmpty(timezone) && !IsValidTimeZoneId(timezone)))
            return BadRequest(new { error = "Country code, three-letter currency codes, reporting framework, timezone or fiscal year are invalid." });

        var targetCompanyId = request.CompanyId ?? CompanyId;
        using var scope = _db.SystemAccessScope("tenant configuration: set jurisdiction");
        return await _db.InTransactionAsync<IActionResult>(async token =>
        {
            // The same transaction lock is acquired by GL posting and fiscal-year setup before
            // those workflows read the company's currency or fiscal-year configuration.
            await _db.AcquireCompanyAccountingConfigurationLockAsync(targetCompanyId, token);
            var profile = await _db.JurisdictionProfiles.SingleOrDefaultAsync(
                x => x.CountryCode == countryCode && x.IsActive, token);
            if (profile is null) return BadRequest(new { error = "The jurisdiction is not in the configured country catalogue." });

            var targetCompany = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(
                x => x.Id == targetCompanyId && x.TenantId == TenantId && x.IsActive, token);
            if (targetCompany is null) return BadRequest(new { error = "The jurisdiction must be assigned to an active company in this tenant." });

            var effectiveBaseCurrency = baseCurrency ?? profile.DefaultCurrency.Trim().ToUpperInvariant();
            if (!IsThreeLetterCurrencyCode(effectiveBaseCurrency))
                return BadRequest(new { error = "The jurisdiction's default base currency is invalid; configure a valid three-letter currency code." });
            var oldFunctionalCurrency = targetCompany.FunctionalCurrency;
            var oldBaseCurrency = targetCompany.BaseCurrency;
            var oldFiscalYearStartMonth = targetCompany.FiscalYearStartMonth;
            var currencyChanged =
                !string.Equals(oldFunctionalCurrency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(oldBaseCurrency, effectiveBaseCurrency, StringComparison.OrdinalIgnoreCase);
            var fiscalYearChanged = oldFiscalYearStartMonth != request.FiscalYearStartMonth;
            if (currencyChanged || fiscalYearChanged)
            {
                var hasJournalEntries = await _db.JournalEntries.AnyAsync(j => j.CompanyId == targetCompanyId, token);
                if (currencyChanged && await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(_db, targetCompanyId, token))
                    return BadRequest(new { error = "The company's base and functional currencies cannot be changed once financial source records or journal entries exist." });
                if (fiscalYearChanged && (hasJournalEntries ||
                    await _db.AccountingPeriods.AnyAsync(p => p.CompanyId == targetCompanyId, token)))
                    return BadRequest(new { error = "The fiscal-year start month cannot be changed once accounting periods or journal entries exist." });
            }

            var row = await _db.TenantJurisdictions.SingleOrDefaultAsync(
                x => x.TenantId == TenantId && x.CompanyId == targetCompanyId && x.CountryCode == profile.CountryCode, token);
            if (row is null)
            {
                row = new TenantJurisdiction { TenantId = TenantId, CompanyId = targetCompanyId, CountryCode = profile.CountryCode };
                _db.TenantJurisdictions.Add(row);
            }
            row.FunctionalCurrency = functionalCurrency!;
            row.FiscalYearStartMonth = request.FiscalYearStartMonth;
            row.ReportingFramework = reportingFramework!;
            row.TaxConfigurationJson = "{}"; // Tax packs require verified, effective-dated legal configuration.
            row.IsPrimary = request.IsPrimary;
            row.ConfigurationStatus = "PendingStatutoryReview";
            targetCompany.FunctionalCurrency = row.FunctionalCurrency;
            targetCompany.BaseCurrency = effectiveBaseCurrency;
            targetCompany.FiscalYearStartMonth = row.FiscalYearStartMonth;
            if (!string.IsNullOrEmpty(timezone)) targetCompany.Timezone = timezone;
            if (request.IsPrimary)
            {
                var others = await _db.TenantJurisdictions.Where(
                    x => x.TenantId == TenantId && x.CompanyId == targetCompanyId && x.Id != row.Id).ToListAsync(token);
                foreach (var other in others) other.IsPrimary = false;
            }

            _audit.Record(targetCompanyId, UserId, "Company.JurisdictionConfigured", "Organisation",
                nameof(TenantJurisdiction), row.Id,
                new { countryCode = row.CountryCode, functionalCurrency = oldFunctionalCurrency,
                    baseCurrency = oldBaseCurrency, fiscalYearStartMonth = oldFiscalYearStartMonth },
                new { countryCode = row.CountryCode, functionalCurrency = row.FunctionalCurrency,
                    baseCurrency = targetCompany.BaseCurrency, fiscalYearStartMonth = row.FiscalYearStartMonth,
                    row.ReportingFramework, row.ConfigurationStatus, row.IsPrimary });
            await _db.SaveChangesAsync(token);
            return Ok(row);
        }, ct);
    }

    [HttpGet("deployment-profiles")]
    public async Task<IActionResult> DeploymentProfiles(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant configuration: list deployment profiles");
        var profiles = await _db.DeploymentProfiles.AsNoTracking().Where(x => x.IsActive)
            .OrderBy(x => x.Code).ThenByDescending(x => x.Version).ToListAsync(ct);
        // Customer onboarding offers only the newest active version of each profile family.
        return Ok(profiles.GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).OrderBy(x => x.Name)
            .Select(x => new { x.Id, x.Code, x.Name, x.Sector, x.Version, x.ConfigurationSchemaVersion, x.ConfigurationJson }));
    }

    [HttpGet("deployment-profiles/{profileId:guid}/preview")]
    public async Task<IActionResult> PreviewDeploymentProfile(Guid profileId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("tenant configuration: preview deployment profile");
        var profile = await _db.DeploymentProfiles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == profileId && x.IsActive, ct);
        if (profile is null) return NotFound();
        if (profile.Version < 1 || profile.ConfigurationSchemaVersion != 1)
            return Conflict(new { error = "The deployment profile version or configuration schema is unsupported." });
        var validationError = ValidateDeploymentProfileConfiguration(profile.ConfigurationJson, out var configuration);
        if (validationError is not null)
            return Conflict(new { error = "The deployment profile configuration is invalid.", detail = validationError });
        return Ok(new
        {
            profile.Id, profile.Code, profile.Name, profile.Sector, profile.Version, profile.ConfigurationSchemaVersion,
            configurationSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ConfigurationJson))),
            configuration,
            application = new
            {
                scope = "Tenant default; legal-company settings remain individually configurable.",
                statutoryConfigurationApplied = false,
                subscriptionEntitlementsOverridden = false,
                existingCompanySettingsOverwritten = false
            },
            requiredCustomerConfiguration = new[]
            {
                "Confirm legal entities and ownership structure.",
                "Configure each company's jurisdiction, functional currency and fiscal year.",
                "Select and validate the applicable accounting framework and statutory tax pack.",
                "Review module entitlements against the active subscription."
            }
        });
    }

    public static string? ValidateDeploymentProfileConfiguration(string json, out JsonElement configuration)
    {
        configuration = default;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return "Configuration must be a JSON object.";
            if (!root.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array ||
                features.GetArrayLength() == 0 ||
                features.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString())))
                return "A non-empty features array of non-blank feature codes is required.";
            var featureCodes = features.EnumerateArray().Select(x => x.GetString()!).ToArray();
            if (featureCodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != featureCodes.Length)
                return "Feature codes must be unique.";
            foreach (var flag in new[] { "multiEntity", "multiCurrency", "multiJurisdiction" })
                if (root.TryGetProperty(flag, out var value) && value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return $"'{flag}' must be a boolean.";
            if (root.TryGetProperty("approvalWorkflow", out var workflow) &&
                (workflow.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(workflow.GetString())))
                return "'approvalWorkflow' must be a non-blank string.";
            if (root.TryGetProperty("reportingFramework", out var framework) &&
                (framework.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(framework.GetString())))
                return "'reportingFramework' must be a non-blank string.";
            if (root.TryGetProperty("reportingFrameworkOptions", out var frameworks) &&
                (frameworks.ValueKind != JsonValueKind.Array || frameworks.GetArrayLength() == 0 ||
                 frameworks.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString()))))
                return "'reportingFrameworkOptions' must be a non-empty array of framework codes.";
            configuration = root.Clone();
            return null;
        }
        catch (JsonException)
        {
            return "ConfigurationJson is not valid JSON.";
        }
    }

    [HttpPut("onboarding")]
    public async Task<IActionResult> UpdateOnboarding([FromBody] UpdateOnboardingRequest request, CancellationToken ct)
    {
        if (DenyManagement() is { } denied) return denied;
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "organisation", "companies", "branches", "members", "jurisdiction", "modules", "workflow", "opening-balances", "review" };
        if (request.CompletedSteps is null || request.CompletedSteps.Any(x => !allowed.Contains(x))) return BadRequest(new { error = "Unknown or missing onboarding steps." });
        using var scope = _db.SystemAccessScope("tenant onboarding: update wizard progress");
        var row = await _db.TenantOnboardings.SingleOrDefaultAsync(x => x.TenantId == TenantId, ct);
        if (row is null) return NotFound();
        DeploymentProfile? selectedProfile = null;
        if (request.DeploymentProfileId.HasValue)
        {
            selectedProfile = await _db.DeploymentProfiles.SingleOrDefaultAsync(x => x.Id == request.DeploymentProfileId && x.IsActive, ct);
            if (selectedProfile is null) return BadRequest(new { error = "The selected deployment profile is unavailable." });
            if (selectedProfile.Version < 1 || selectedProfile.ConfigurationSchemaVersion != 1)
                return Conflict(new { error = "The selected deployment profile version or configuration schema is unsupported." });
            var profileError = ValidateDeploymentProfileConfiguration(selectedProfile.ConfigurationJson, out _);
            if (profileError is not null)
                return Conflict(new { error = "The selected deployment profile has an invalid configuration and cannot be applied.", detail = profileError });
        }
        if (request.Completed)
        {
            var required = new[] { "organisation", "companies", "jurisdiction", "review" };
            if (required.Any(x => !request.CompletedSteps.Contains(x)))
                return BadRequest(new { error = "Organisation, companies, jurisdiction and review steps must be completed." });
            if (!request.DeploymentProfileId.HasValue)
                return BadRequest(new { error = "Select a deployment profile before completing onboarding." });
            var companyIds = await _db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == TenantId && x.IsActive).Select(x => x.Id).ToListAsync(ct);
            if (companyIds.Count == 0) return BadRequest(new { error = "At least one active legal company is required." });
            var configuredCompanyIds = await _db.TenantJurisdictions.Where(x => x.TenantId == TenantId && x.IsPrimary && x.CompanyId.HasValue)
                .Select(x => x.CompanyId!.Value).ToListAsync(ct);
            if (companyIds.Any(x => !configuredCompanyIds.Contains(x)))
                return BadRequest(new { error = "Every active legal company must have a primary jurisdiction configuration." });
            var hasAdminMembership = await _db.CompanyMemberships.IgnoreQueryFilters().AnyAsync(x => x.UserId == UserId && x.IsActive &&
                x.MembershipRole == "Administrator" && companyIds.Contains(x.CompanyId), ct);
            if (!hasAdminMembership) return BadRequest(new { error = "An active company administrator membership is required." });
        }
        row.CompletedStepsJson = JsonSerializer.Serialize(request.CompletedSteps.Distinct());
        var previousProfileId = row.DeploymentProfileId;
        var previousAppliedVersion = row.AppliedDeploymentProfileVersion;
        var previousConfigurationHash = row.AppliedDeploymentProfileConfigurationSha256;
        var selectedConfigurationHash = selectedProfile is null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(selectedProfile.ConfigurationJson)));
        var profileApplicationChanged = selectedProfile is not null && (previousProfileId != selectedProfile.Id ||
            previousAppliedVersion != selectedProfile.Version ||
            !string.Equals(previousConfigurationHash, selectedConfigurationHash, StringComparison.Ordinal));
        row.DeploymentProfileId = request.DeploymentProfileId;
        if (selectedProfile is null)
        {
            row.AppliedDeploymentProfileVersion = null;
            row.AppliedDeploymentProfileConfigurationSha256 = null;
            row.AppliedDeploymentProfileAt = null;
        }
        else if (profileApplicationChanged)
        {
            row.AppliedDeploymentProfileVersion = selectedProfile.Version;
            row.AppliedDeploymentProfileConfigurationSha256 = selectedConfigurationHash;
            row.AppliedDeploymentProfileAt = DateTime.UtcNow;
        }
        // A deployment profile is a tenant default, not a legal-entity amendment.
        // Existing companies retain their independently configured sector and status.
        row.Status = request.Completed ? "Completed" : "InProgress";
        row.CompletedAt = request.Completed ? DateTime.UtcNow : null;
        if (profileApplicationChanged)
        {
            _db.PlatformAuditEvents.Add(new PlatformAuditEvent
            {
                ActorUserId = UserId,
                TenantId = TenantId,
                Action = "Tenant.DeploymentProfileApplied",
                TargetType = "DeploymentProfile",
                TargetId = selectedProfile!.Id.ToString(),
                Outcome = "Succeeded",
                DetailsJson = JsonSerializer.Serialize(new
                {
                    selectedProfile.Code,
                    selectedProfile.Sector,
                    selectedProfile.Version,
                    selectedProfile.ConfigurationSchemaVersion,
                    configurationSha256 = selectedConfigurationHash,
                    applicationScope = "TenantDefault",
                    statutoryConfigurationApplied = false,
                    subscriptionEntitlementsOverridden = false
                })
            });
        }
        else if (selectedProfile is null && previousProfileId.HasValue)
        {
            _db.PlatformAuditEvents.Add(new PlatformAuditEvent
            {
                ActorUserId = UserId,
                TenantId = TenantId,
                Action = "Tenant.DeploymentProfileCleared",
                TargetType = "DeploymentProfile",
                TargetId = previousProfileId.Value.ToString(),
                Outcome = "Succeeded",
                DetailsJson = JsonSerializer.Serialize(new
                {
                    previousAppliedVersion,
                    previousConfigurationHash,
                    applicationScope = "TenantDefault"
                })
            });
        }
        await _db.SaveChangesAsync(ct);
        return Ok(new { row.Status, row.CompletedStepsJson, row.DeploymentProfileId, row.AppliedDeploymentProfileVersion, row.AppliedDeploymentProfileConfigurationSha256, row.AppliedDeploymentProfileAt, row.CompletedAt });
    }
}

public sealed record CreateLegalCompanyRequest(string Name, string? RegistrationNo, string? Currency = null,
    string? FunctionalCurrency = null, int FiscalYearStartMonth = 1, string? Timezone = "UTC",
    string? Sector = null, Guid? ParentCompanyId = null, decimal? OwnershipPercentage = null, bool? IsPublicSectorEntity = null);
public sealed record CreateBranchRequest(string Code, string Name, Guid? ParentBranchId = null);
public sealed record AssignBranchRequest(Guid? BranchId);
public sealed record CreateDepartmentRequest(string Name, Guid? BranchId = null, Guid? CostCentreId = null, Guid? ManagerId = null);
public sealed record CreateCostCentreRequest(string Code, string Name, Guid? ParentId = null, Guid? BranchId = null, Guid? SegmentId = null);
public sealed record UpdateBranchRequest(string Code, string Name, Guid? ParentBranchId = null);
public sealed record UpdateDepartmentRequest(string Name, Guid? BranchId = null, Guid? CostCentreId = null, Guid? ManagerId = null, bool ClearManager = false);
public sealed record UpdateCostCentreRequest(string Code, string Name, Guid? ParentId = null, Guid? BranchId = null, Guid? SegmentId = null, bool ClearSegment = false);
public sealed record AddCompanyMemberRequest(Guid UserId, Guid RoleId);
public sealed record InviteCompanyUserRequest(string Email, Guid RoleId);
public sealed record ConfigureJurisdictionRequest(string CountryCode, string FunctionalCurrency, int FiscalYearStartMonth,
    string ReportingFramework, bool IsPrimary = false, Guid? CompanyId = null, string? Timezone = null, string? BaseCurrency = null);
public sealed record UpdateOnboardingRequest(string[] CompletedSteps, Guid? DeploymentProfileId = null, bool Completed = false);

public sealed record UpdateZimbabweTaxProfileRequest(string ZimbabweTaxpayerTin);
