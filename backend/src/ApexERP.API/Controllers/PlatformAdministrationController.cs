using System.Security.Cryptography;
using System.Net.Mail;
using System.Text;
using ApexERP.Domain.Entities;
using ApexERP.Application.Security;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using ApexERP.API.Authorization;
using ApexERP.API.Services;
using System.Globalization;
using System.Text.Json;

namespace ApexERP.API.Controllers;

/// <summary>
/// Separate control-plane API. Tenant SUPER_ADMIN is not sufficient: callers must receive
/// the platform_admin=true claim from a separately controlled platform identity provider.
/// </summary>
[ApiController]
[Route("api/platform")]
[Authorize(AuthenticationSchemes = "PlatformBearer", Policy = "PlatformAdmin")]
[ModulePermissionExempt]
public sealed class PlatformAdministrationController : ControllerBase
{
    private readonly ApexErpDbContext _db;
    private readonly AuthService _auth;
    private readonly IEmailDeliveryService _email;
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    public PlatformAdministrationController(ApexErpDbContext db, AuthService auth, IEmailDeliveryService email, IConfiguration configuration, IWebHostEnvironment environment) { _db = db; _auth = auth; _email = email; _configuration = configuration; _environment = environment; }

    [HttpGet("plans")]
    public async Task<IActionResult> Plans(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: list subscription plans");
        return Ok(await _db.SubscriptionPlans.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct));
    }

    [HttpPost("plans")]
    public async Task<IActionResult> CreatePlan([FromBody] CreatePlanRequest request, CancellationToken ct)
    {
        var code = request.Code?.Trim().ToUpperInvariant();
        var name = request.Name?.Trim();
        var currency = (request.Currency ?? "USD").Trim().ToUpperInvariant();
        var moduleCodes = (request.ModuleCodes ?? Array.Empty<string>())
            .Select(x => x?.Trim() ?? string.Empty).ToArray();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 80 || name is null || name.Length is < 2 or > 200 ||
            request.MaxSeats < 1 || request.MaxCompanies < 1 ||
            request.MonthlyPrice.HasValue && request.MonthlyPrice.Value < 0 || currency.Length != 3 || currency.Any(ch => ch is < 'A' or > 'Z') ||
            moduleCodes.Length > 100 || moduleCodes.Any(x => x.Length is < 1 or > 80) ||
            moduleCodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != moduleCodes.Length)
            return BadRequest(new { error = "Plan code/name, limits, non-negative price, currency or module catalogue values are invalid." });

        using var scope = _db.SystemAccessScope("platform admin: create subscription plan");
        if (await _db.SubscriptionPlans.AnyAsync(x => x.Code == code, ct))
            return Conflict(new { error = "A plan with this code already exists." });

        var plan = new SubscriptionPlan
        {
            Code = code, Name = name, Description = request.Description?.Trim() ?? "",
            MaxSeats = request.MaxSeats, MaxCompanies = request.MaxCompanies,
            ModuleCodesJson = System.Text.Json.JsonSerializer.Serialize(moduleCodes),
            MonthlyPrice = request.MonthlyPrice, Currency = currency,
            IsPubliclyAvailable = request.IsPubliclyAvailable, IsActive = true
        };
        _db.SubscriptionPlans.Add(plan);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("subscription-plan.created", "SubscriptionPlan", plan.Id.ToString(), null, ct);
        return Created($"/api/platform/plans/{plan.Id}", new { plan.Id, plan.Code });
    }

    [HttpPost("tenants")]
    public async Task<IActionResult> ProvisionTenant([FromBody] ProvisionTenantRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.OrganisationName) || string.IsNullOrWhiteSpace(request.InitialCompanyName) ||
            string.IsNullOrWhiteSpace(request.AdministratorEmail))
            return BadRequest(new { error = "Organisation, initial company and administrator email are required." });
        if (request.FiscalYearStartMonth is < 1 or > 12)
            return BadRequest(new { error = "Fiscal year start month must be between 1 and 12." });

        var organisationName = request.OrganisationName.Trim();
        var legalName = request.LegalName?.Trim();
        var companyName = request.InitialCompanyName.Trim();
        var email = request.AdministratorEmail.Trim().ToLowerInvariant();
        var currency = (request.Currency ?? "USD").Trim().ToUpperInvariant();
        var timeZone = (request.TimeZone ?? "UTC").Trim();
        if (organisationName.Length is < 2 or > 200 || companyName.Length is < 2 or > 250 ||
            (legalName is not null && legalName.Length > 250))
            return BadRequest(new { error = "Organisation and company names must be between 2 and 250 characters; legal name cannot exceed 250 characters." });
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var parsedEmail) ||
            !string.Equals(parsedEmail.Address, email, StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "A valid administrator email address is required." });
        if (currency.Length != 3 || currency.Any(ch => ch is < 'A' or > 'Z'))
            return BadRequest(new { error = "Enter a three-letter ISO 4217 currency code." });
        if (timeZone.Length is < 1 or > 100)
            return BadRequest(new { error = "A valid IANA time-zone identifier is required." });
        try { _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone); }
        catch (TimeZoneNotFoundException) { return BadRequest(new { error = "The time-zone identifier is not recognised." }); }
        catch (InvalidTimeZoneException) { return BadRequest(new { error = "The time-zone identifier is invalid." }); }
        if (request.TrialDays < 0 || request.TrialDays > (DateTime.MaxValue - DateTime.UtcNow).TotalDays)
            return BadRequest(new { error = "Trial days must be zero or a valid positive duration." });
        var trialEndsAt = request.TrialDays > 0 ? DateTime.UtcNow.AddDays(request.TrialDays) : (DateTime?)null;

        using var scope = _db.SystemAccessScope("platform admin: provision customer tenant");
        var plan = await _db.SubscriptionPlans.SingleOrDefaultAsync(x => x.Id == request.PlanId && x.IsActive, ct);
        if (plan is null) return BadRequest(new { error = "An active subscription plan is required." });

        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        var tenant = new CustomerOrganisation
        {
            Name = organisationName, LegalName = legalName, IsActive = true
        };
        var company = new Company
        {
            TenantId = tenant.Id, Tenant = tenant, Name = request.InitialCompanyName.Trim(),
            BaseCurrency = currency,
            FunctionalCurrency = currency,
            FiscalYearStartMonth = request.FiscalYearStartMonth,
            Timezone = timeZone, Sector = string.IsNullOrWhiteSpace(request.Sector) ? null : request.Sector.Trim()
        };
        _db.CustomerOrganisations.Add(tenant);
        _db.Companies.Add(company);
        await _db.SaveChangesAsync(ct);
        var adminRole = new Role { CompanyId = company.Id, Name = "Administrator", IsSystemRole = true, PermissionsJson = System.Text.Json.JsonSerializer.Serialize(new[] { "*" }) };
        _db.Roles.Add(adminRole);
        await _db.SaveChangesAsync(ct);
        _db.TenantSubscriptions.Add(new TenantSubscription
        {
            TenantId = tenant.Id, PlanId = plan.Id, Status = request.TrialDays > 0 ? "Trial" : "Active",
            StartsAt = DateTime.UtcNow, TrialEndsAt = trialEndsAt,
            CurrentPeriodEndsAt = trialEndsAt
        });
        _db.TenantOnboardings.Add(new TenantOnboarding { TenantId = tenant.Id, Status = "Provisioned" });
        var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
        var adminInvitation = new TenantAdministratorInvitation
        {
            TenantId = tenant.Id, CompanyId = company.Id, Email = email,
            TokenHash = tokenHash, ExpiresAt = DateTime.UtcNow.AddHours(48)
        };
        _db.TenantAdministratorInvitations.Add(adminInvitation);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.provisioned", "CustomerOrganisation", tenant.Id.ToString(),
            new { companyId = company.Id, planId = plan.Id }, ct, tenant.Id);
        if (transaction is not null) await transaction.CommitAsync(ct);

        var emailSent = false;
        var publicAppUrl = _configuration["PUBLIC_APP_URL"];
        var invitationUrl = Uri.TryCreate(publicAppUrl, UriKind.Absolute, out var appUri) &&
            (appUri.Scheme == Uri.UriSchemeHttps || appUri.Scheme == Uri.UriSchemeHttp)
            ? new UriBuilder(new Uri(appUri, "/accept-invitation"))
            {
                Fragment = $"token={Uri.EscapeDataString(rawToken)}&email={Uri.EscapeDataString(adminInvitation.Email)}"
            }.Uri.ToString()
            : null;
        var acceptanceInstructions = invitationUrl is not null
            ? $"Accept your invitation here: {invitationUrl}"
            : "Open your ApexERP site and visit /accept-invitation, then enter the invitation token and invited email below.";
        try
        {
            emailSent = await _email.SendAsync(adminInvitation.Email, "ApexERP organisation administrator invitation",
                $"You have been invited as the initial administrator for {tenant.Name}.\n\n{acceptanceInstructions}\n\nInvitation token: {rawToken}\n\nThis single-use invitation expires in 48 hours.");
        }
        catch { emailSent = false; }
        return Created($"/api/platform/tenants/{tenant.Id}", new
        {
            tenantId = tenant.Id, companyId = company.Id, invitationToken = emailSent ? null : rawToken,
            invitationEmailSent = emailSent, invitationExpiresAt = adminInvitation.ExpiresAt, onboardingStatus = "Provisioned"
        });
    }

    [HttpGet("tenants/{tenantId:guid}")]
    public async Task<IActionResult> TenantOverview(Guid tenantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: view tenant operations");
        var tenant = await _db.CustomerOrganisations.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Id == tenantId)
            .Select(x => new { x.Id, x.Name, x.LegalName, x.IsActive })
            .SingleOrDefaultAsync(ct);
        if (tenant is null) return NotFound();
        var companies = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => new { x.Id, x.Name, x.IsActive }).ToListAsync(ct);
        var subscription = await _db.TenantSubscriptions.AsNoTracking()
            .Where(x => x.TenantId == tenantId).OrderByDescending(x => x.CreatedAt)
            .Select(x => new { x.Id, x.PlanId, x.Status, x.TrialEndsAt, x.CurrentPeriodEndsAt, x.SuspendedAt, x.CancelledAt,
                x.PendingPlanId, x.PendingPlanEffectiveAt, x.PendingSeatOverride, x.PendingCompanyOverride,
                x.SeatOverride, x.CompanyOverride })
            .FirstOrDefaultAsync(ct);
        var onboarding = await _db.TenantOnboardings.AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => new { x.Status, x.CompletedStepsJson, x.CompletedAt, x.BlockedReason })
            .SingleOrDefaultAsync(ct);
        return Ok(new { tenant, companies, subscription, onboarding });
    }

    [HttpPost("tenants/{tenantId:guid}/subscriptions/{subscriptionId:guid}/lifecycle")]
    public async Task<IActionResult> ChangeSubscription(Guid tenantId, Guid subscriptionId,
        [FromBody] SubscriptionLifecycleRequest request, CancellationToken ct)
    {
        if (request.Status is not ("Trial" or "Active" or "Suspended" or "Cancelled"))
            return BadRequest(new { error = "Status must be Trial, Active, Suspended or Cancelled." });
        if (request.SeatOverride is < 1 || request.CompanyOverride is < 1)
            return BadRequest(new { error = "Seat and company overrides must be positive when supplied." });
        if (request.PeriodEndsAt.HasValue && request.PeriodEndsAt.Value <= DateTimeOffset.UtcNow)
            return BadRequest(new { error = "The subscription period end must be in the future." });

        using var scope = _db.SystemAccessScope("platform admin: change subscription lifecycle");
        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(tenantId, "subscription-commercial", ct);
        var sub = await _db.TenantSubscriptions.SingleOrDefaultAsync(
            x => x.Id == subscriptionId && x.TenantId == tenantId, ct);
        if (sub is null) return NotFound();
        if (sub.Status == request.Status && !request.PlanId.HasValue &&
            !request.SeatOverride.HasValue && !request.CompanyOverride.HasValue && !request.PeriodEndsAt.HasValue)
            return Ok(new { sub.Id, sub.Status, sub.SuspendedAt, sub.CancelledAt, unchanged = true });
        if (!CanTransitionSubscription(sub.Status, request.Status))
            return Conflict(new { error = $"Subscription cannot transition from {sub.Status} to {request.Status}." });
        if (request.PlanId.HasValue && !await _db.SubscriptionPlans.AnyAsync(
            x => x.Id == request.PlanId.Value && x.IsActive, ct))
            return BadRequest(new { error = "The selected plan is not active." });

        var periodEnd = request.PeriodEndsAt?.UtcDateTime ?? sub.CurrentPeriodEndsAt;
        if (request.Status == "Trial" && !request.PeriodEndsAt.HasValue)
            return BadRequest(new { error = "A trial transition requires an explicit future period end." });
        if (request.Status == "Active" && (!periodEnd.HasValue || periodEnd.Value <= DateTime.UtcNow))
            return BadRequest(new { error = "Activation requires a future subscription period end." });
        if (sub.Status == "Cancelled" && request.Status == "Active" &&
            (!request.PlanId.HasValue || !request.PeriodEndsAt.HasValue))
            return BadRequest(new { error = "Reactivation of a cancelled subscription requires an active plan and a new future period end." });

        var previousStatus = sub.Status;
        var previousPlanId = sub.PlanId;
        if (request.PlanId.HasValue)
        {
            sub.PlanId = request.PlanId.Value;
            sub.PendingPlanId = null; sub.PendingPlanEffectiveAt = null;
            sub.PendingSeatOverride = null; sub.PendingCompanyOverride = null;
        }
        if (request.SeatOverride.HasValue) sub.SeatOverride = request.SeatOverride.Value;
        if (request.CompanyOverride.HasValue) sub.CompanyOverride = request.CompanyOverride.Value;
        if (request.PeriodEndsAt.HasValue) sub.CurrentPeriodEndsAt = request.PeriodEndsAt.Value.UtcDateTime;

        switch (request.Status)
        {
            case "Trial":
                sub.TrialEndsAt = request.PeriodEndsAt!.Value.UtcDateTime;
                sub.CurrentPeriodEndsAt = sub.TrialEndsAt;
                sub.SuspendedAt = null; sub.CancelledAt = null;
                break;
            case "Active":
                sub.TrialEndsAt = null; sub.SuspendedAt = null; sub.CancelledAt = null;
                break;
            case "Suspended":
                sub.SuspendedAt = DateTime.UtcNow; sub.CancelledAt = null;
                break;
            case "Cancelled":
                sub.CancelledAt = DateTime.UtcNow; sub.SuspendedAt = null;
                sub.PendingPlanId = null; sub.PendingPlanEffectiveAt = null;
                sub.PendingSeatOverride = null; sub.PendingCompanyOverride = null;
                break;
        }
        sub.Status = request.Status;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("subscription.lifecycle.transitioned", "TenantSubscription", sub.Id.ToString(),
            new { tenantId, previousStatus, newStatus = sub.Status, previousPlanId, newPlanId = sub.PlanId,
                currentPeriodEndsAt = sub.CurrentPeriodEndsAt }, ct, tenantId);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(new { sub.Id, sub.Status, sub.SuspendedAt, sub.CancelledAt, sub.CurrentPeriodEndsAt });
    }

    public static bool CanTransitionLifecycleJob(string current, string target)
    {
        if (current == target) return true;
        return (current, target) switch
        {
            ("Queued", "Dispatched" or "Running" or "Failed" or "Cancelled") => true,
            ("AwaitingProvider", "Queued" or "Dispatched" or "Running" or "Failed" or "Cancelled") => true,
            ("Dispatching", "Queued" or "Dispatched" or "Running" or "Failed") => true,
            ("Dispatched", "Running" or "Succeeded" or "Failed" or "Cancelled") => true,
            ("Running", "Succeeded" or "Failed" or "Cancelled") => true,
            _ => false
        };
    }

    public static bool CanTransitionSubscription(string current, string target) =>
        (current, target) switch
        {
            ("Trial", "Active" or "Suspended" or "Cancelled") => true,
            ("Active", "Suspended" or "Cancelled") => true,
            ("Suspended", "Active" or "Cancelled") => true,
            ("Cancelled", "Active") => true,
            _ => false
        };

    [HttpPost("tenants/{tenantId:guid}/subscriptions/{subscriptionId:guid}/plan-change")]
    public async Task<IActionResult> ScheduleSubscriptionPlanChange(Guid tenantId, Guid subscriptionId,
        [FromBody] SubscriptionPlanChangeRequest request, CancellationToken ct)
    {
        if (request.EffectiveAt <= DateTimeOffset.UtcNow)
            return BadRequest(new { error = "Plan changes must have a future effective date and time." });
        if (request.SeatOverride is < 1 || request.CompanyOverride is < 1)
            return BadRequest(new { error = "Seat and company overrides must be positive when supplied." });
        using var scope = _db.SystemAccessScope("platform admin: schedule subscription plan change");
        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(tenantId, "subscription-commercial", ct);
        var sub = await _db.TenantSubscriptions.SingleOrDefaultAsync(
            x => x.Id == subscriptionId && x.TenantId == tenantId, ct);
        if (sub is null) return NotFound();
        if (sub.Status == "Cancelled") return Conflict(new { error = "Cancelled subscriptions must be reactivated before scheduling a plan change." });
        if (sub.PendingPlanId.HasValue) return Conflict(new { error = "A plan change is already scheduled for this subscription." });
        var plan = await _db.SubscriptionPlans.SingleOrDefaultAsync(
            x => x.Id == request.PlanId && x.IsActive, ct);
        if (plan is null) return BadRequest(new { error = "The selected plan is not active." });
        if (plan.Id == sub.PlanId && !request.SeatOverride.HasValue && !request.CompanyOverride.HasValue)
            return BadRequest(new { error = "The selected plan and limits are already in effect." });

        sub.PendingPlanId = plan.Id;
        sub.PendingPlanEffectiveAt = request.EffectiveAt.UtcDateTime;
        sub.PendingSeatOverride = request.SeatOverride;
        sub.PendingCompanyOverride = request.CompanyOverride;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("subscription.plan-change.scheduled", "TenantSubscription", sub.Id.ToString(),
            new { tenantId, previousPlanId = sub.PlanId, newPlanId = plan.Id,
                effectiveAt = sub.PendingPlanEffectiveAt, request.SeatOverride, request.CompanyOverride }, ct, tenantId);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Accepted(new { sub.Id, pendingPlanId = sub.PendingPlanId,
            pendingEffectiveAt = sub.PendingPlanEffectiveAt });
    }

    [HttpDelete("tenants/{tenantId:guid}/subscriptions/{subscriptionId:guid}/plan-change")]
    public async Task<IActionResult> CancelSubscriptionPlanChange(Guid tenantId, Guid subscriptionId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: cancel scheduled subscription plan change");
        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.AcquireTenantCapacityLockAsync(tenantId, "subscription-commercial", ct);
        var sub = await _db.TenantSubscriptions.SingleOrDefaultAsync(
            x => x.Id == subscriptionId && x.TenantId == tenantId, ct);
        if (sub is null) return NotFound();
        if (!sub.PendingPlanId.HasValue) return NotFound();
        var cancelledPlanId = sub.PendingPlanId;
        sub.PendingPlanId = null; sub.PendingPlanEffectiveAt = null;
        sub.PendingSeatOverride = null; sub.PendingCompanyOverride = null;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("subscription.plan-change.cancelled", "TenantSubscription", sub.Id.ToString(),
            new { tenantId, cancelledPlanId }, ct, tenantId);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(new { sub.Id, planChangeCancelled = true });
    }


    [HttpPost("invitations/accept")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> AcceptAdministratorInvitation([FromBody] AcceptInvitationRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName))
            return BadRequest(new { error = "Invitation token, email, first name and last name are required." });
        var passwordProblem = PasswordPolicy.Validate(request.Password, request.Email);
        if (passwordProblem != null) return BadRequest(new { error = passwordProblem });

        using var scope = _db.SystemAccessScope("onboarding: accept initial administrator invitation");
        await using var capacityTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(ct) : null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Token)));
        var invitation = await _db.TenantAdministratorInvitations.SingleOrDefaultAsync(x => x.TokenHash == hash, ct);
        if (invitation is null || invitation.AcceptedAt != null || invitation.ExpiresAt <= DateTime.UtcNow ||
            !string.Equals(invitation.Email, request.Email.Trim(), StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Invitation is invalid, expired or already used." });
        await _db.AcquireTenantCapacityLockAsync(invitation.TenantId, "seat-limit", ct);

        var tenantIsActive = await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == invitation.TenantId && x.IsActive, ct);
        var companyIsActive = await _db.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == invitation.CompanyId && x.TenantId == invitation.TenantId && x.IsActive, ct);
        if (!tenantIsActive || !companyIsActive)
            return Conflict(new { error = "The tenant or initial company is no longer active. Contact the platform administrator." });

        var subscription = await _db.TenantSubscriptions.Where(x => x.TenantId == invitation.TenantId).OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (subscription is null || subscription.Status is not ("Active" or "Trial") ||
            (subscription.TrialEndsAt.HasValue && subscription.TrialEndsAt.Value <= DateTime.UtcNow) ||
            (subscription.CurrentPeriodEndsAt.HasValue && subscription.CurrentPeriodEndsAt.Value <= DateTime.UtcNow))
            return StatusCode(402, new { error = "The tenant subscription is inactive or expired." });
        var plan = await _db.SubscriptionPlans.SingleAsync(x => x.Id == subscription.PlanId, ct);
        var seatLimit = subscription.SeatOverride > 0 ? subscription.SeatOverride : plan.MaxSeats;
        if (seatLimit < 1) return StatusCode(402, new { error = "The subscription has no administrator seat available." });
        var activeSeats = await _db.CompanyMemberships.IgnoreQueryFilters().Where(x => x.IsActive)
            .Join(_db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == invitation.TenantId && x.IsActive),
                m => m.CompanyId, c => c.Id, (m,c) => m.UserId).Distinct().CountAsync(ct);
        var pendingCompanySeats = await _db.CompanyUserInvitations.CountAsync(x => x.TenantId == invitation.TenantId && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        var pendingAdminSeats = await _db.TenantAdministratorInvitations.CountAsync(x => x.TenantId == invitation.TenantId && x.Id != invitation.Id && x.AcceptedAt == null && x.ExpiresAt > DateTime.UtcNow, ct);
        if (activeSeats + pendingCompanySeats + pendingAdminSeats >= seatLimit)
            return StatusCode(402, new { error = "The subscription seat limit has been reached.", seatLimit });
        if (await _db.Users.IgnoreQueryFilters().AnyAsync(x => x.Email == invitation.Email, ct))
            return Conflict(new { error = "An account with this email already exists. Ask the platform administrator to issue a user invitation." });

        var role = await _db.Roles.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.CompanyId == invitation.CompanyId && x.Name == "Administrator" && x.IsSystemRole, ct);
        if (role is null) return StatusCode(500, new { error = "Initial administrator role is missing." });

        var user = new User
        {
            CompanyId = invitation.CompanyId, Email = invitation.Email,
            PasswordHash = AuthService.HashPassword(request.Password), FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(), RoleId = role.Id, IsActive = true
        };
        try
        {
            var claimedAt = DateTime.UtcNow;
            var claimed = await _db.TenantAdministratorInvitations
                .Where(x => x.Id == invitation.Id && x.AcceptedAt == null && x.ExpiresAt > claimedAt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.AcceptedAt, claimedAt), ct);
            if (claimed != 1) return BadRequest(new { error = "Invitation is invalid, expired or already used." });
            invitation.AcceptedAt = claimedAt;
            _db.Users.Add(user);
            await _db.SaveChangesAsync(ct);
            _db.CompanyMemberships.Add(new CompanyMembership
            {
                CompanyId = invitation.CompanyId, UserId = user.Id, MembershipRole = "Administrator",
                IsDefault = true, IsActive = true, ValidFrom = DateTime.UtcNow, RoleId = role.Id
            });
            invitation.AcceptedUserId = user.Id;
            var onboarding = await _db.TenantOnboardings.SingleAsync(x => x.TenantId == invitation.TenantId, ct);
            onboarding.Status = "AdministratorCreated";
            onboarding.CompletedStepsJson = System.Text.Json.JsonSerializer.Serialize(new[] { "tenant-provisioned", "initial-company-created", "initial-administrator-created" });
            await _db.SaveChangesAsync(ct);
            if (capacityTransaction is not null) await capacityTransaction.CommitAsync(ct);
        }
        catch
        {
            if (capacityTransaction is not null) await capacityTransaction.RollbackAsync(ct);
            throw;
        }
        var login = await _auth.IssueTokensAsync(user, HttpContext.Connection.RemoteIpAddress?.ToString(), null, ct);
        var sameSite = Enum.TryParse<SameSiteMode>(_configuration["Auth:CookieSameSite"], true, out var mode) ? mode : SameSiteMode.Strict;
        Response.Cookies.Append(AuthController.RefreshCookie, login.RefreshToken, new CookieOptions
        {
            HttpOnly = true, Secure = !_environment.IsDevelopment() || Request.IsHttps, SameSite = sameSite,
            Expires = DateTimeOffset.UtcNow.Add(AuthService.RefreshLifetime), Path = "/", IsEssential = true
        });
        return Ok(_configuration.GetValue("Auth:RefreshTokenCookieOnly", true) ? login with { RefreshToken = string.Empty } : login);
    }


    [HttpGet("tenants")]
    public async Task<IActionResult> Tenants([FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 200);
        using var scope = _db.SystemAccessScope("platform admin: list customer tenants");
        var total = await _db.CustomerOrganisations.IgnoreQueryFilters().CountAsync(ct);
        var rows = await _db.CustomerOrganisations.IgnoreQueryFilters().AsNoTracking().OrderBy(x => x.Name)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new { x.Id, x.Name, x.LegalName, x.IsActive, CompanyCount = x.Companies.Count })
            .ToListAsync(ct);
        return Ok(new { page, pageSize, total, items = rows });
    }

    [HttpGet("deployment-profiles")]
    public async Task<IActionResult> PlatformDeploymentProfiles(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: list deployment templates");
        return Ok(await _db.DeploymentProfiles.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct));
    }

    [HttpPost("deployment-profiles")]
    public async Task<IActionResult> CreateDeploymentProfile([FromBody] DeploymentProfileRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.Sector)) return BadRequest(new { error = "Code, name and sector are required." });
        if (request.ConfigurationSchemaVersion != 1)
            return BadRequest(new { error = "Only deployment profile configuration schema version 1 is supported." });
        var configurationError = OrganisationManagementController.ValidateDeploymentProfileConfiguration(request.ConfigurationJson ?? "{}", out _);
        if (configurationError is not null) return BadRequest(new { error = "Deployment profile configuration is invalid.", detail = configurationError });
        using var scope = _db.SystemAccessScope("platform admin: create deployment template");
        var code = request.Code.Trim().ToUpperInvariant();
        if (await _db.DeploymentProfiles.AnyAsync(x => x.Code == code, ct)) return Conflict();
        var row = new DeploymentProfile { Code = code, Name = request.Name.Trim(), Sector = request.Sector.Trim().ToUpperInvariant(),
            ConfigurationJson = request.ConfigurationJson ?? "{}", Version = 1, ConfigurationSchemaVersion = request.ConfigurationSchemaVersion, IsActive = true };
        _db.DeploymentProfiles.Add(row);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("deployment-profile.created", "DeploymentProfile", row.Id.ToString(), null, ct);
        return Created($"/api/platform/deployment-profiles/{row.Id}", new { row.Id, row.Code, row.Version, row.ConfigurationSchemaVersion });
    }

    [HttpPost("deployment-profiles/{profileId:guid}/versions")]
    public async Task<IActionResult> CreateDeploymentProfileVersion(Guid profileId, [FromBody] DeploymentProfileVersionRequest request, CancellationToken ct)
    {
        if (request.ConfigurationSchemaVersion != 1)
            return BadRequest(new { error = "Only deployment profile configuration schema version 1 is supported." });
        var configurationError = OrganisationManagementController.ValidateDeploymentProfileConfiguration(request.ConfigurationJson ?? "{}", out _);
        if (configurationError is not null)
            return BadRequest(new { error = "Deployment profile configuration is invalid.", detail = configurationError });

        using var scope = _db.SystemAccessScope("platform admin: create deployment profile version");
        var previous = await _db.DeploymentProfiles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == profileId && x.IsActive, ct);
        if (previous is null) return NotFound();
        var latestVersion = await _db.DeploymentProfiles
            .Where(x => x.Code == previous.Code)
            .MaxAsync(x => (int?)x.Version, ct) ?? previous.Version;
        var row = new DeploymentProfile
        {
            Code = previous.Code,
            Name = string.IsNullOrWhiteSpace(request.Name) ? previous.Name : request.Name.Trim(),
            Sector = string.IsNullOrWhiteSpace(request.Sector) ? previous.Sector : request.Sector.Trim().ToUpperInvariant(),
            ConfigurationJson = request.ConfigurationJson ?? "{}",
            Version = checked(latestVersion + 1),
            ConfigurationSchemaVersion = request.ConfigurationSchemaVersion,
            IsActive = true
        };
        _db.DeploymentProfiles.Add(row);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("deployment-profile.version-created", "DeploymentProfile", row.Id.ToString(),
            System.Text.Json.JsonSerializer.Serialize(new { previous.Id, previous.Version, previous.ConfigurationSchemaVersion }), ct);
        return Created($"/api/platform/deployment-profiles/{row.Id}", new { row.Id, row.Code, row.Version, row.ConfigurationSchemaVersion });
    }

    [HttpGet("jurisdictions")]
    public async Task<IActionResult> PlatformJurisdictions(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: list jurisdiction catalogue");
        return Ok(await _db.JurisdictionProfiles.AsNoTracking().OrderBy(x => x.CountryName).ToListAsync(ct));
    }

    [HttpPost("jurisdictions")]
    public async Task<IActionResult> CreateJurisdiction([FromBody] JurisdictionProfileRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.CountryCode) || request.CountryCode.Trim().Length != 2 ||
            string.IsNullOrWhiteSpace(request.CountryName) || string.IsNullOrWhiteSpace(request.DefaultCurrency) ||
            request.DefaultCurrency.Trim().Length != 3)
            return BadRequest(new { error = "ISO country code, country name and ISO currency are required." });
        using var scope = _db.SystemAccessScope("platform admin: register jurisdiction defaults");
        var code = request.CountryCode.Trim().ToUpperInvariant();
        if (await _db.JurisdictionProfiles.AnyAsync(x => x.CountryCode == code, ct)) return Conflict();
        var row = new JurisdictionProfile { CountryCode = code, CountryName = request.CountryName.Trim(),
            DefaultCurrency = request.DefaultCurrency.Trim().ToUpperInvariant(), DefaultTimeZone = request.DefaultTimeZone ?? "UTC",
            DefaultReportingFramework = request.DefaultReportingFramework ?? "IFRS", IsActive = true };
        _db.JurisdictionProfiles.Add(row);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("jurisdiction-profile.created", "JurisdictionProfile", row.Id.ToString(), null, ct);
        return Created($"/api/platform/jurisdictions/{row.Id}", new { row.Id, row.CountryCode });
    }

    [HttpPost("tenants/{tenantId:guid}/support-grants")]
    public async Task<IActionResult> RequestSupportGrant(Guid tenantId, [FromBody] SupportGrantRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.DurationMinutes is < 5 or > 240)
            return BadRequest(new { error = "A reason and duration between 5 and 240 minutes are required." });
        using var scope = _db.SystemAccessScope("platform admin: request time-limited customer support access");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var actor = CurrentActorId();
        var grant = new TenantSupportGrant { TenantId = tenantId, RequestedBy = actor, Reason = request.Reason.Trim(),
            Status = "PendingApproval", ExpiresAt = DateTime.UtcNow.AddMinutes(request.DurationMinutes) };
        _db.TenantSupportGrants.Add(grant);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("support-grant.requested", "TenantSupportGrant", grant.Id.ToString(), new { request.DurationMinutes }, ct);
        return Created($"/api/platform/tenants/{tenantId}/support-grants/{grant.Id}", new { grant.Id, grant.Status, grant.ExpiresAt });
    }

    [HttpPost("support-grants/{grantId:guid}/approve")]
    public async Task<IActionResult> ApproveSupportGrant(Guid grantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: approve customer support access");
        var grant = await _db.TenantSupportGrants.SingleOrDefaultAsync(x => x.Id == grantId, ct);
        if (grant is null) return NotFound();
        var actor = CurrentActorId();
        if (grant.RequestedBy == actor) return Forbid();
        if (grant.Status != "PendingApproval" || grant.ExpiresAt <= DateTime.UtcNow) return Conflict(new { error = "Grant is not pending or has expired." });
        grant.ApprovedBy = actor; grant.Status = "Approved";
        await _db.SaveChangesAsync(ct);
        await AuditAsync("support-grant.approved", "TenantSupportGrant", grant.Id.ToString(), null, ct);
        return Ok(new { grant.Id, grant.Status, grant.ExpiresAt });
    }

    [HttpPost("support-grants/{grantId:guid}/revoke")]
    public async Task<IActionResult> RevokeSupportGrant(Guid grantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: revoke customer support access");
        var grant = await _db.TenantSupportGrants.SingleOrDefaultAsync(x => x.Id == grantId, ct);
        if (grant is null) return NotFound();
        grant.Status = "Revoked"; grant.RevokedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("support-grant.revoked", "TenantSupportGrant", grant.Id.ToString(), null, ct);
        return Ok(new { grant.Id, grant.Status });
    }

    [HttpPost("tenants/{tenantId:guid}/operational-checks")]
    public async Task<IActionResult> RecordOperationalCheck(Guid tenantId, [FromBody] OperationalCheckRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.CheckCode) || !new[] { "Healthy", "Degraded", "Failed", "Unknown" }.Contains(request.Status))
            return BadRequest(new { error = "A check code and valid status are required." });
        using var scope = _db.SystemAccessScope("platform admin: record tenant operational diagnostic");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var row = new TenantOperationalCheck { TenantId = tenantId, CheckCode = request.CheckCode.Trim(),
            Status = request.Status, CheckedAt = DateTime.UtcNow, DurationMilliseconds = request.DurationMilliseconds,
            DetailsJson = request.DetailsJson };
        _db.TenantOperationalChecks.Add(row);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.operational-check.recorded", "TenantOperationalCheck", row.Id.ToString(), new { row.CheckCode, row.Status }, ct);
        return Ok(row);
    }

    [HttpPost("tenants/{tenantId:guid}/lifecycle-jobs")]
    public async Task<IActionResult> QueueLifecycleJob(Guid tenantId, [FromBody] LifecycleJobRequest request, CancellationToken ct)
    {
        var types = new[] { "Provision", "Diagnostics", "Backup", "Restore", "Export", "Offboard" };
        if (!types.Contains(request.JobType) || string.IsNullOrWhiteSpace(request.RequestedBy))
            return BadRequest(new { error = "A supported job type and requester are required." });
        using var scope = _db.SystemAccessScope("platform admin: queue tenant lifecycle operation");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var providerReady = !string.IsNullOrWhiteSpace(_configuration["Operations:WorkerUrl"]) && !string.IsNullOrWhiteSpace(_configuration["Operations:WorkerSecret"]);
        var job = new TenantLifecycleJob { TenantId = tenantId, JobType = request.JobType,
            RequestedBy = request.RequestedBy.Trim(), Status = providerReady ? "Queued" : "AwaitingProvider" };
        _db.TenantLifecycleJobs.Add(job);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.lifecycle-job.queued", "TenantLifecycleJob", job.Id.ToString(), new { job.JobType }, ct);
        return Accepted(new { job.Id, job.Status, job.JobType });
    }



    [HttpPut("tenants/{tenantId:guid}/sla-policy")]
    public async Task<IActionResult> ConfigureSlaPolicy(Guid tenantId, [FromBody] SlaPolicyRequest request, CancellationToken ct)
    {
        if (request.AvailabilityTargetPercent is <= 0 or > 100 || request.ResponseTargetMinutes < 1 ||
            request.ResolutionTargetMinutes < request.ResponseTargetMinutes || request.MonitoringWindowDays is < 1 or > 90)
            return BadRequest(new { error = "SLA targets are outside permitted ranges." });
        try { using var parsedHours = JsonDocument.Parse(request.BusinessHoursJson ?? "{}"); _ = TimeZoneInfo.FindSystemTimeZoneById(request.BusinessTimeZone ?? "UTC"); }
        catch { return BadRequest(new { error = "Business hours JSON or time zone is invalid." }); }
        using var scope = _db.SystemAccessScope("platform admin: configure tenant SLA policy");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var policy = await _db.TenantSlaPolicies.SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (policy is null) { policy = new TenantSlaPolicy { TenantId = tenantId }; _db.TenantSlaPolicies.Add(policy); }
        policy.SupportTier = request.SupportTier ?? "Standard";
        policy.AvailabilityTargetPercent = request.AvailabilityTargetPercent;
        policy.ResponseTargetMinutes = request.ResponseTargetMinutes;
        policy.ResolutionTargetMinutes = request.ResolutionTargetMinutes;
        policy.MonitoringWindowDays = request.MonitoringWindowDays;
        policy.BusinessTimeZone = request.BusinessTimeZone ?? "UTC";
        policy.BusinessHoursJson = request.BusinessHoursJson ?? "{}";
        policy.IsActive = true;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.sla-policy.updated", "TenantSlaPolicy", policy.Id.ToString(), null, ct);
        return Ok(policy);
    }

    [HttpGet("tenants/{tenantId:guid}/sla")]
    public async Task<IActionResult> TenantSla(Guid tenantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: inspect tenant SLA performance");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var policy = await _db.TenantSlaPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId, ct);
        if (policy is null) return NotFound(new { error = "No SLA policy is configured for this tenant." });
        var since = DateTime.UtcNow.AddDays(-policy.MonitoringWindowDays);
        var checks = await _db.TenantOperationalChecks.AsNoTracking().Where(x => x.TenantId == tenantId && x.CheckedAt >= since).ToListAsync(ct);
        var totalChecks = checks.Count;
        var healthyChecks = checks.Count(x => x.Status == "Healthy");
        var availability = totalChecks == 0 ? (decimal?)null : Math.Round((decimal)healthyChecks / totalChecks * 100m, 3);
        var incidents = await _db.TenantSlaIncidents.AsNoTracking().Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.OpenedAt).Take(500).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var incidentMetrics = incidents.Select(x => new
        {
            x.Id, x.IncidentNumber, x.Severity, x.Status, x.Summary, x.OpenedAt, x.FirstResponseAt, x.ResolvedAt,
            responseBreached = x.FirstResponseAt == null && BusinessMinutesBetween(x.OpenedAt, now, policy.BusinessTimeZone, policy.BusinessHoursJson) > x.ResponseTargetMinutes,
            resolutionBreached = x.ResolvedAt == null && BusinessMinutesBetween(x.OpenedAt, now, policy.BusinessTimeZone, policy.BusinessHoursJson) > x.ResolutionTargetMinutes,
            responseMinutes = x.FirstResponseAt.HasValue ? (double?)BusinessMinutesBetween(x.OpenedAt, x.FirstResponseAt.Value, policy.BusinessTimeZone, policy.BusinessHoursJson) : null,
            resolutionMinutes = x.ResolvedAt.HasValue ? (double?)BusinessMinutesBetween(x.OpenedAt, x.ResolvedAt.Value, policy.BusinessTimeZone, policy.BusinessHoursJson) : null
        }).ToList();
        return Ok(new { policy, windowStart = since, availabilityPercent = availability,
            availabilityTargetMet = availability.HasValue && availability.Value >= policy.AvailabilityTargetPercent,
            checks = new { total = totalChecks, healthy = healthyChecks, failed = checks.Count(x => x.Status == "Failed"), degraded = checks.Count(x => x.Status == "Degraded") },
            incidents = incidentMetrics,
            breachedResponseCount = incidentMetrics.Count(x => x.responseBreached),
            breachedResolutionCount = incidentMetrics.Count(x => x.resolutionBreached) });
    }

    [HttpPost("tenants/{tenantId:guid}/sla-incidents")]
    public async Task<IActionResult> CreateSlaIncident(Guid tenantId, [FromBody] CreateSlaIncidentRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Summary) || !new[] { "Critical", "High", "Medium", "Low" }.Contains(request.Severity))
            return BadRequest(new { error = "Incident summary and valid severity are required." });
        using var scope = _db.SystemAccessScope("platform admin: open tenant SLA incident");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var policy = await _db.TenantSlaPolicies.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.IsActive, ct);
        var incident = new TenantSlaIncident
        {
            TenantId = tenantId, IncidentNumber = $"INC-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
            Severity = request.Severity, Summary = request.Summary.Trim(), Status = "Open",
            ResponseTargetMinutes = policy?.ResponseTargetMinutes ?? 240,
            ResolutionTargetMinutes = policy?.ResolutionTargetMinutes ?? 2880,
            AssignedTo = request.AssignedTo
        };
        _db.TenantSlaIncidents.Add(incident);
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.sla-incident.opened", "TenantSlaIncident", incident.Id.ToString(), new { incident.IncidentNumber, incident.Severity }, ct);
        return Created($"/api/platform/sla-incidents/{incident.Id}", incident);
    }

    [HttpPut("sla-incidents/{incidentId:guid}")]
    public async Task<IActionResult> UpdateSlaIncident(Guid incidentId, [FromBody] UpdateSlaIncidentRequest request, CancellationToken ct)
    {
        if (!new[] { "Open", "Investigating", "Resolved" }.Contains(request.Status))
            return BadRequest(new { error = "Incident status must be Open, Investigating or Resolved." });
        using var scope = _db.SystemAccessScope("platform admin: update tenant SLA incident");
        var incident = await _db.TenantSlaIncidents.SingleOrDefaultAsync(x => x.Id == incidentId, ct);
        if (incident is null) return NotFound();
        if (incident.Status == "Resolved") return Conflict(new { error = "Resolved incidents are immutable." });
        incident.Status = request.Status;
        if (request.Status is "Investigating" or "Resolved") incident.FirstResponseAt ??= DateTime.UtcNow;
        if (request.Status == "Resolved") { incident.ResolvedAt = DateTime.UtcNow; incident.ResolutionNotes = request.ResolutionNotes; }
        if (request.AssignedTo.HasValue) incident.AssignedTo = request.AssignedTo;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.sla-incident.updated", "TenantSlaIncident", incident.Id.ToString(), new { request.Status }, ct);
        return Ok(incident);
    }

    [HttpGet("overview")]
    public async Task<IActionResult> PlatformOverview(CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: platform operations overview");
        var tenants = await _db.CustomerOrganisations.IgnoreQueryFilters().CountAsync(ct);
        var activeTenants = await _db.CustomerOrganisations.IgnoreQueryFilters().CountAsync(x => x.IsActive, ct);
        var subscriptions = await _db.TenantSubscriptions.AsNoTracking().GroupBy(x => x.Status)
            .Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(ct);
        var failedJobs = await _db.TenantLifecycleJobs.AsNoTracking().CountAsync(x => x.Status == "Failed", ct);
        var pendingSupport = await _db.TenantSupportGrants.AsNoTracking().CountAsync(x => x.Status == "PendingApproval", ct);
        return Ok(new { tenants, activeTenants, subscriptions, failedLifecycleJobs = failedJobs, pendingSupportApprovals = pendingSupport });
    }

    [HttpPut("plans/{planId:guid}")]
    public async Task<IActionResult> UpdatePlan(Guid planId, [FromBody] CreatePlanRequest request, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var currency = (request.Currency ?? "USD").Trim().ToUpperInvariant();
        var moduleCodes = (request.ModuleCodes ?? Array.Empty<string>())
            .Select(x => x?.Trim() ?? string.Empty).ToArray();
        if (name is null || name.Length is < 2 or > 200 || request.MaxSeats < 1 || request.MaxCompanies < 1 ||
            request.MonthlyPrice < 0 || currency.Length != 3 || currency.Any(ch => ch is < 'A' or > 'Z') ||
            moduleCodes.Length > 100 || moduleCodes.Any(x => x.Length is < 1 or > 80) ||
            moduleCodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != moduleCodes.Length)
            return BadRequest(new { error = "Plan name, limits, non-negative price, currency or module catalogue values are invalid." });
        using var scope = _db.SystemAccessScope("platform admin: update subscription plan");
        var plan = await _db.SubscriptionPlans.SingleOrDefaultAsync(x => x.Id == planId, ct);
        if (plan is null) return NotFound();
        if (await _db.TenantSubscriptions.AnyAsync(x => x.PlanId == planId || x.PendingPlanId == planId, ct))
            return Conflict(new { error = "A plan referenced by a current or scheduled customer subscription is immutable. Create a new plan code for the revised offer and schedule customer changes separately." });
        plan.Name = name; plan.Description = request.Description?.Trim() ?? "";
        plan.MaxSeats = request.MaxSeats; plan.MaxCompanies = request.MaxCompanies;
        plan.ModuleCodesJson = System.Text.Json.JsonSerializer.Serialize(moduleCodes);
        plan.MonthlyPrice = request.MonthlyPrice; plan.Currency = currency;
        plan.IsPubliclyAvailable = request.IsPubliclyAvailable;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("subscription-plan.updated", "SubscriptionPlan", plan.Id.ToString(), null, ct);
        return Ok(new { plan.Id, plan.Code, plan.MaxSeats, plan.MaxCompanies });
    }

    [HttpGet("tenants/{tenantId:guid}/operational-checks")]
    public async Task<IActionResult> OperationalChecks(Guid tenantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: inspect tenant operational checks");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        var rows = await _db.TenantOperationalChecks.AsNoTracking().Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CheckedAt).Take(200).ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("tenants/{tenantId:guid}/lifecycle-jobs")]
    public async Task<IActionResult> LifecycleJobs(Guid tenantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: inspect tenant lifecycle jobs");
        if (!await _db.CustomerOrganisations.IgnoreQueryFilters().AnyAsync(x => x.Id == tenantId, ct)) return NotFound();
        return Ok(await _db.TenantLifecycleJobs.AsNoTracking().Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct));
    }


    [HttpPost("lifecycle-jobs/{jobId:guid}/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> LifecycleJobCallback(Guid jobId, CancellationToken ct)
    {
        var secret = _configuration["Operations:WorkerSecret"];
        if (string.IsNullOrWhiteSpace(secret)) return StatusCode(503, new { error = "Operations callback authentication is not configured." });
        var timestamp = Request.Headers["X-Apex-Timestamp"].ToString();
        var signature = Request.Headers["X-Apex-Signature"].ToString();
        if (!OperationsWorkerCallbackSecurity.IsTimestampValid(
                timestamp, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out _) ||
            string.IsNullOrWhiteSpace(signature))
            return Unauthorized();

        const int maxCallbackBodyBytes = 64 * 1024;
        if (Request.ContentLength is long contentLength && contentLength > maxCallbackBodyBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Callback body exceeds the 64 KiB limit." });

        await using var bodyBuffer = new MemoryStream();
        var bodyChunk = new byte[8192];
        while (true)
        {
            var bytesRead = await Request.Body.ReadAsync(bodyChunk.AsMemory(), ct);
            if (bytesRead == 0) break;
            if (bodyBuffer.Length + bytesRead > maxCallbackBodyBytes)
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Callback body exceeds the 64 KiB limit." });
            await bodyBuffer.WriteAsync(bodyChunk.AsMemory(0, bytesRead), ct);
        }

        string body;
        try { body = new UTF8Encoding(false, true).GetString(bodyBuffer.ToArray()); }
        catch (DecoderFallbackException) { return BadRequest(new { error = "Callback body must be valid UTF-8 JSON." }); }

        var expected = TenantLifecycleDispatcher.Sign(secret, timestamp + "\n" + body);
        byte[] suppliedBytes;
        try { suppliedBytes = Convert.FromHexString(signature); } catch { return Unauthorized(); }
        var expectedBytes = Convert.FromHexString(expected);
        if (suppliedBytes.Length != expectedBytes.Length || !CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes))
            return Unauthorized();
        JsonDocument payload;
        try { payload = JsonDocument.Parse(body); } catch { return BadRequest(new { error = "Callback body must be valid JSON." }); }
        using (payload)
        {
            var root = payload.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return BadRequest(new { error = "Callback body must be a JSON object." });

            if (!TryGetOptionalString(root, "status", out var status) ||
                !TryGetOptionalString(root, "periodEndsAt", out var periodEndsAt) ||
                !TryGetOptionalString(root, "planId", out var planIdValue) ||
                !TryGetOptionalString(root, "externalBillingReference", out var externalBillingReference) ||
                !TryGetOptionalString(root, "externalJobReference", out var externalJobReference) ||
                !TryGetOptionalString(root, "resultSummary", out var resultSummary))
                return BadRequest(new { error = "Callback string fields must contain JSON strings or null." });

            if (periodEndsAt?.Length > 64 || planIdValue?.Length > 36 ||
                externalBillingReference?.Length > 200 || externalJobReference?.Length > 200 ||
                resultSummary?.Length > 2000)
                return BadRequest(new { error = "Callback field length exceeds the permitted limit." });

            if (status is not ("Running" or "Succeeded" or "Failed")) return BadRequest(new { error = "Callback status must be Running, Succeeded or Failed." });
            using var scope = _db.SystemAccessScope("operations worker: authenticated lifecycle callback");
            var job = await _db.TenantLifecycleJobs.SingleOrDefaultAsync(x => x.Id == jobId, ct);
            if (job is null) return NotFound();
            await using var callbackTransaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
                ? await _db.Database.BeginTransactionAsync(ct) : null;
            if (job.JobType == "Renewal")
                await _db.AcquireTenantCapacityLockAsync(job.TenantId, "subscription-commercial", ct);
            await _db.Entry(job).ReloadAsync(ct);
            if (job.Status is "Succeeded" or "Failed" or "Cancelled")
            {
                if (job.Status == status) return Ok(new { job.Id, job.Status, job.CompletedAt, replayed = true });
                return Conflict(new { error = "Lifecycle job is already terminal." });
            }
            if (!CanTransitionLifecycleJob(job.Status, status))
                return Conflict(new { error = $"Lifecycle job cannot transition from {job.Status} to {status}." });

            TenantSubscription? renewedSubscription = null;
            DateTime? renewalPeriodEnd = null;
            if (job.JobType == "Renewal" && status == "Succeeded")
            {
                if (periodEndsAt is null ||
                    !DateTimeOffset.TryParse(periodEndsAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedPeriod) ||
                    parsedPeriod <= DateTimeOffset.UtcNow)
                    return BadRequest(new { error = "A successful renewal callback must include a future periodEndsAt timestamp." });
                renewedSubscription = await _db.TenantSubscriptions.Where(x => x.TenantId == job.TenantId)
                    .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
                if (renewedSubscription is null) return Conflict(new { error = "Tenant subscription record is missing." });
                if (renewedSubscription.Status == "Cancelled")
                    return Conflict(new { error = "A cancelled subscription cannot be renewed through a pending renewal request; the platform administrator must reactivate it." });
                renewalPeriodEnd = parsedPeriod.UtcDateTime;
                if (root.TryGetProperty("planId", out _))
                {
                    if (!Guid.TryParse(planIdValue, out var planId) ||
                        !await _db.SubscriptionPlans.AnyAsync(x => x.Id == planId && x.IsActive, ct))
                        return BadRequest(new { error = "Renewal callback referenced an invalid or inactive plan." });
                    renewedSubscription.PlanId = planId;
                    renewedSubscription.PendingPlanId = null;
                    renewedSubscription.PendingPlanEffectiveAt = null;
                    renewedSubscription.PendingSeatOverride = null;
                    renewedSubscription.PendingCompanyOverride = null;
                }
                if (root.TryGetProperty("externalBillingReference", out _))
                    renewedSubscription.ExternalBillingReference = externalBillingReference;
            }

            job.Status = status;
            if (status == "Running") job.StartedAt ??= DateTime.UtcNow;
            if (status is "Succeeded" or "Failed") job.CompletedAt = DateTime.UtcNow;
            if (root.TryGetProperty("externalJobReference", out _)) job.ExternalJobReference = externalJobReference;
            if (root.TryGetProperty("resultSummary", out _)) job.ResultSummary = resultSummary;
            if (renewedSubscription is not null && renewalPeriodEnd.HasValue)
            {
                renewedSubscription.Status = "Active"; renewedSubscription.TrialEndsAt = null;
                renewedSubscription.CurrentPeriodEndsAt = renewalPeriodEnd.Value;
                renewedSubscription.SuspendedAt = null; renewedSubscription.CancelledAt = null;
            }
            await _db.SaveChangesAsync(ct);
            await AuditAsync("tenant.lifecycle-job.worker-callback", "TenantLifecycleJob", job.Id.ToString(),
                new { status, jobType = job.JobType, renewalApplied = renewedSubscription is not null }, ct, job.TenantId);
            if (callbackTransaction is not null) await callbackTransaction.CommitAsync(ct);
            return Ok(new { job.Id, job.Status, job.CompletedAt });
        }
    }

    [HttpPut("lifecycle-jobs/{jobId:guid}")]
    public async Task<IActionResult> UpdateLifecycleJob(Guid jobId, [FromBody] LifecycleJobStatusRequest request, CancellationToken ct)
    {
        var transitions = new[] { "Dispatched", "Running", "Succeeded", "Failed", "Cancelled" };
        if (!transitions.Contains(request.Status)) return BadRequest(new { error = "Unsupported lifecycle job status." });
        using var scope = _db.SystemAccessScope("platform admin: update tenant lifecycle job");
        var job = await _db.TenantLifecycleJobs.SingleOrDefaultAsync(x => x.Id == jobId, ct);
        if (job is null) return NotFound();
        await using var transaction = _db.Database.IsRelational() && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        if (job.JobType == "Renewal")
            await _db.AcquireTenantCapacityLockAsync(job.TenantId, "subscription-commercial", ct);
        await _db.Entry(job).ReloadAsync(ct);
        if (job.Status is "Succeeded" or "Failed" or "Cancelled") return Conflict(new { error = "Terminal lifecycle jobs cannot be changed." });
        if (!CanTransitionLifecycleJob(job.Status, request.Status))
            return Conflict(new { error = $"Lifecycle job cannot transition from {job.Status} to {request.Status}." });
        if (request.Status == "Running") { job.StartedAt ??= DateTime.UtcNow; }
        if (request.Status is "Succeeded" or "Failed" or "Cancelled") job.CompletedAt = DateTime.UtcNow;
        job.Status = request.Status; job.ExternalJobReference = request.ExternalJobReference ?? job.ExternalJobReference;
        job.ResultSummary = request.ResultSummary;
        await _db.SaveChangesAsync(ct);
        await AuditAsync("tenant.lifecycle-job.status-changed", "TenantLifecycleJob", job.Id.ToString(), new { request.Status }, ct, job.TenantId);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return Ok(new { job.Id, job.Status, job.StartedAt, job.CompletedAt });
    }

    [HttpGet("support-grants/{grantId:guid}/diagnostics")]
    public async Task<IActionResult> SupportDiagnostics(Guid grantId, CancellationToken ct)
    {
        using var scope = _db.SystemAccessScope("platform admin: access approved time-limited support diagnostics");
        var grant = await _db.TenantSupportGrants.SingleOrDefaultAsync(x => x.Id == grantId, ct);
        if (grant is null) return NotFound();
        if (grant.Status != "Approved" || grant.RevokedAt.HasValue || grant.ExpiresAt <= DateTime.UtcNow)
            return Forbid();
        var checks = await _db.TenantOperationalChecks.AsNoTracking().Where(x => x.TenantId == grant.TenantId)
            .OrderByDescending(x => x.CheckedAt).Take(100).ToListAsync(ct);
        var jobs = await _db.TenantLifecycleJobs.AsNoTracking().Where(x => x.TenantId == grant.TenantId)
            .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync(ct);
        await AuditAsync("support-grant.diagnostics-accessed", "TenantSupportGrant", grant.Id.ToString(), null, ct);
        return Ok(new { grant.TenantId, grant.ExpiresAt, checks, jobs });
    }


    private static bool TryGetOptionalString(JsonElement root, string propertyName, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(propertyName, out var property)) return true;
        if (property.ValueKind == JsonValueKind.Null) return true;
        if (property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString();
        return true;
    }

    private static double BusinessMinutesBetween(DateTime startUtc, DateTime endUtc, string timeZoneId, string hoursJson)
    {
        if (endUtc <= startUtc) return 0;
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc), zone);
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(endUtc, DateTimeKind.Utc), zone);
        var start = TimeSpan.Zero;
        var finish = TimeSpan.FromDays(1);
        var days = new HashSet<int>(Enumerable.Range(0, 7));
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(hoursJson) ? "{}" : hoursJson);
            if (doc.RootElement.TryGetProperty("start", out var startValue) &&
                TimeSpan.TryParse(startValue.GetString(), CultureInfo.InvariantCulture, out var parsedStart)) start = parsedStart;
            if (doc.RootElement.TryGetProperty("end", out var endValue) &&
                TimeSpan.TryParse(endValue.GetString(), CultureInfo.InvariantCulture, out var parsedEnd)) finish = parsedEnd;
            if (doc.RootElement.TryGetProperty("days", out var dayValues) && dayValues.ValueKind == JsonValueKind.Array)
                days = dayValues.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).Where(x => x is >= 0 and <= 6).ToHashSet();
        }
        catch { /* Policy writes validate JSON; invalid legacy values fall back to 24/7 measurement. */ }
        if (finish <= start) return 0;
        var total = 0d;
        for (var date = startLocal.Date; date <= endLocal.Date; date = date.AddDays(1))
        {
            if (!days.Contains((int)date.DayOfWeek)) continue;
            var windowStart = date.Add(start);
            var windowEnd = date.Add(finish);
            var from = startLocal > windowStart ? startLocal : windowStart;
            var to = endLocal < windowEnd ? endLocal : windowEnd;
            if (to > from) total += (to - from).TotalMinutes;
        }
        return total;
    }

    private Guid CurrentActorId() => Guid.TryParse(User.FindFirst("sub")?.Value, out var id)
        ? id : throw new UnauthorizedAccessException("Platform actor identity is missing.");

    private async Task AuditAsync(string action, string targetType, string targetId, object? details, CancellationToken ct, Guid? tenantId = null)
    {
        _db.PlatformAuditEvents.Add(new PlatformAuditEvent
        {
            ActorUserId = Guid.TryParse(User.FindFirst("sub")?.Value, out var actor) ? actor : null,
            TenantId = tenantId,
            Action = action, TargetType = targetType, TargetId = targetId,
            CorrelationId = HttpContext.TraceIdentifier,
            DetailsJson = details is null ? null : System.Text.Json.JsonSerializer.Serialize(details)
        });
        await _db.SaveChangesAsync(ct);
    }
}

public sealed record CreatePlanRequest(string Code, string Name, string? Description, int MaxSeats,
    int MaxCompanies, string[]? ModuleCodes, decimal? MonthlyPrice, string? Currency, bool IsPubliclyAvailable);
public sealed record ProvisionTenantRequest(string OrganisationName, string? LegalName, string InitialCompanyName,
    string AdministratorEmail, Guid PlanId, int TrialDays = 30, int FiscalYearStartMonth = 1,
    string? Currency = "USD", string? TimeZone = "UTC", string? Sector = null);
public sealed record SubscriptionLifecycleRequest(string Status, DateTimeOffset? PeriodEndsAt = null, Guid? PlanId = null, int? SeatOverride = null, int? CompanyOverride = null);
public sealed record SubscriptionPlanChangeRequest(Guid PlanId, DateTimeOffset EffectiveAt, int? SeatOverride = null, int? CompanyOverride = null);
public sealed record DeploymentProfileRequest(string Code, string Name, string Sector, string? ConfigurationJson = "{}", int ConfigurationSchemaVersion = 1);
public sealed record DeploymentProfileVersionRequest(string? Name, string? Sector, string? ConfigurationJson = "{}", int ConfigurationSchemaVersion = 1);
public sealed record JurisdictionProfileRequest(string CountryCode, string CountryName, string DefaultCurrency, string? DefaultTimeZone = "UTC", string? DefaultReportingFramework = "IFRS");
public sealed record SupportGrantRequest(string Reason, int DurationMinutes = 60);
public sealed record OperationalCheckRequest(string CheckCode, string Status, long? DurationMilliseconds = null, string? DetailsJson = null);
public sealed record LifecycleJobRequest(string JobType, string RequestedBy);
public sealed record LifecycleJobStatusRequest(string Status, string? ExternalJobReference = null, string? ResultSummary = null);
public sealed record SlaPolicyRequest(string? SupportTier, decimal AvailabilityTargetPercent, int ResponseTargetMinutes, int ResolutionTargetMinutes, int MonitoringWindowDays = 30, string? BusinessTimeZone = "UTC", string? BusinessHoursJson = "{}");
public sealed record CreateSlaIncidentRequest(string Severity, string Summary, Guid? AssignedTo = null);
public sealed record UpdateSlaIncidentRequest(string Status, string? ResolutionNotes = null, Guid? AssignedTo = null);
public sealed record AcceptInvitationRequest(string Token, string Email, string Password, string FirstName, string LastName);
