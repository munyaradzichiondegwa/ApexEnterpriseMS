using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.API.Authorization;
using ApexERP.API.Services;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

public sealed record CreateVendorPortalInvitationRequest(Guid TenderNoticeId, Guid VendorId, int ValidityHours = 72);
public sealed record VendorSelfRegistrationRequest(Guid CompanyId, string Name, string Email, string? Contact = null, string? Phone = null, string? Address = null, string? Category = null);
public sealed record VerifyVendorRegistrationEmailRequest(string Token);
public sealed record ResendVendorRegistrationVerificationRequest(Guid RegistrationId, string Email);
public sealed record VendorPortalBidSubmissionRequest(decimal PriceAmount, string SubmissionEvidenceReference, string SubmissionDocumentSha256);

/// <summary>
/// Restricted supplier access for a single company, tender and vendor. Invitation secrets are
/// high-entropy, stored only as SHA-256 hashes, expire, and cannot be used to submit a second bid.
/// This portal does not expose internal company data or procurement administration operations.
/// </summary>
[Route("api/v1/vendor-portal")]
public sealed class VendorPortalController : ApiControllerBase
{
    private const string InvitationKeyPrefix = "procurement.vendor-portal.invitation:";
    private const string RegistrationVerificationKeyPrefix = "procurement.vendor-registration.email-verification:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly TenderService _tender;
    private readonly EvidenceService? _evidence;
    private readonly IEmailDeliveryService? _email;
    private readonly IConfiguration? _configuration;

    public VendorPortalController(ApexErpDbContext db, TenderService tender,
        IEmailDeliveryService? email = null, IConfiguration? configuration = null,
        EvidenceService? evidence = null)
    {
        _db = db;
        _tender = tender;
        _evidence = evidence;
        _email = email;
        _configuration = configuration;
    }

    /// <summary>
    /// Public supplier registration. Registration creates an unapproved supplier record only;
    /// it cannot create invitations, submit bids, set bank details or confer procurement eligibility.
    /// </summary>
    [HttpPost("registrations")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> RegisterSupplier(VendorSelfRegistrationRequest request, CancellationToken ct)
    {
        if (request.CompanyId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200 ||
            string.IsNullOrWhiteSpace(request.Email) || request.Email.Trim().Length > 254 ||
            (request.Contact?.Length ?? 0) > 160 || (request.Phone?.Length ?? 0) > 40 ||
            (request.Address?.Length ?? 0) > 500 || (request.Category?.Length ?? 0) > 100)
            return BadRequest(new { error = "A company, supplier name and valid contact email are required; optional fields must be within their length limits." });

        var email = request.Email.Trim();
        try { _ = new MailAddress(email); }
        catch (FormatException) { return BadRequest(new { error = "Enter a valid supplier contact email address." }); }

        using var systemAccess = _db.SystemAccessScope("vendor portal: public supplier self-registration");
        var company = await _db.Companies.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == request.CompanyId && x.IsActive && x.TenantId != null, ct);
        if (company == null)
            return NotFound(new { error = "The procuring organisation is not available for supplier registration." });
        var activeTenant = await _db.CustomerOrganisations.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(x => x.Id == company.TenantId && x.IsActive, ct);
        if (!activeTenant)
            return NotFound(new { error = "The procuring organisation is not available for supplier registration." });

        var normalizedEmail = email.ToUpperInvariant();
        var verificationToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
        var verificationHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(verificationToken)));
        Vendor? registeredVendor = null;
        var created = await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync(
                $"vendor-self-registration:{company.Id:N}:{normalizedEmail}", token);
            var duplicate = await _db.Vendors.IgnoreQueryFilters().AsNoTracking().AnyAsync(x =>
                x.CompanyId == company.Id && x.Email != null && x.Email.ToUpper() == normalizedEmail, token);
            if (duplicate) return false;

            registeredVendor = new Vendor
            {
                CompanyId = company.Id,
                Code = "SELF-" + Guid.NewGuid().ToString("N")[..16].ToUpperInvariant(),
                Name = request.Name.Trim(),
                Email = email,
                Contact = string.IsNullOrWhiteSpace(request.Contact) ? null : request.Contact.Trim(),
                Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
                Address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim(),
                Category = string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim(),
                Currency = "USD",
                BankDetailsJson = null,
                IsApproved = false,
                IsBlacklisted = false,
                TaxClearanceValidTo = null,
                RegistrationValidTo = null,
                CreatedBy = null
            };
            _db.Vendors.Add(registeredVendor);
            _db.AuditLogs.Add(new AuditLogEntry
            {
                CompanyId = company.Id,
                UserId = null,
                Action = "Vendor.SelfRegistrationSubmitted",
                Module = "Procurement",
                EntityType = nameof(Vendor),
                EntityId = registeredVendor.Id,
                AfterValueJson = JsonSerializer.Serialize(new
                {
                    registeredVendor.Code,
                    registeredVendor.Name,
                    EmailSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email))),
                    ApprovalStatus = "Pending",
                    BankDetailsProvided = false
                }, JsonOptions)
            });
            var verification = new VendorRegistrationEmailVerificationDocument(1, registeredVendor.Id,
                company.Id, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email))),
            verificationHash, DateTime.UtcNow.AddHours(24), "Pending", null);
            _db.CompanySettings.Add(new CompanySetting
            {
                CompanyId = company.Id,
                Key = RegistrationVerificationKeyPrefix + registeredVendor.Id.ToString("N"),
                Value = JsonSerializer.Serialize(verification, JsonOptions),
                CreatedBy = null
            });
            await _db.SaveChangesAsync(token);
            return true;
        }, ct);
        if (!created)
            return Conflict(new { error = "A supplier using this email address is already registered with this organisation." });
        var vendor = registeredVendor!;

        var emailStatus = "NotConfigured";
        if (_email != null)
        {
            try
            {
                var sent = await _email.SendAsync(email, "Verify your supplier registration",
                    $"Your supplier registration with {company.Name} has been received. " +
                    $"To verify ownership of this email address, submit this one-time token at the supplier portal: {verificationToken}. " +
                    "The token expires in 24 hours. Verification does not approve your supplier or grant tender access.", ct);
                emailStatus = sent ? "AcceptedBySmtpRelay" : "NotConfigured";
            }
            catch { emailStatus = "DeliveryFailed"; }
        }
        return Accepted(new
        {
            registrationId = vendor.Id,
            supplierCode = vendor.Code,
            status = "PendingEmailVerification",
            emailDispatchStatus = emailStatus,
            message = emailStatus == "AcceptedBySmtpRelay"
                ? "Registration received. Verify the email address using the token sent to that address. Supplier eligibility remains pending independent approval."
                : "Registration received but email verification could not be dispatched. Request a new verification email or contact the procuring organisation. Supplier eligibility remains disabled."
        });
    }

    [HttpPost("registrations/verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> VerifySupplierRegistrationEmail(
        VerifyVendorRegistrationEmailRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 256)
            return BadRequest(new { error = "A valid email-verification token is required." });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Token.Trim())));
        using var systemAccess = _db.SystemAccessScope("vendor portal: verify supplier registration email");
        var setting = await _db.CompanySettings.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Key.StartsWith(RegistrationVerificationKeyPrefix) &&
                 x.Value.Contains(hash), ct);
        if (setting == null) return BadRequest(new { error = "The verification token is invalid or has expired." });
        VendorRegistrationEmailVerificationDocument? document;
        try { document = JsonSerializer.Deserialize<VendorRegistrationEmailVerificationDocument>(setting.Value, JsonOptions); }
        catch (JsonException) { return BadRequest(new { error = "The verification record is invalid; contact the procuring organisation." }); }
        if (document == null || document.SchemaVersion != 1 ||
            string.IsNullOrWhiteSpace(document.TokenSha256) || document.TokenSha256.Length != hash.Length ||
            !document.TokenSha256.All(Uri.IsHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(document.TokenSha256), Convert.FromHexString(hash)))
            return BadRequest(new { error = "The verification token is invalid or has expired." });
        if (document.Status == "Verified")
            return Ok(new { status = "Verified", message = "This supplier email address has already been verified." });
        if (document.Status != "Pending" || document.ExpiresAtUtc <= DateTime.UtcNow)
            return BadRequest(new { error = "The verification token is invalid or has expired." });
        var company = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Id == document.CompanyId && x.IsActive && x.TenantId.HasValue, ct);
        var tenantActive = company != null && await _db.CustomerOrganisations.IgnoreQueryFilters()
            .AnyAsync(x => x.Id == company.TenantId && x.IsActive, ct);
        var vendor = await _db.Vendors.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Id == document.VendorId && x.CompanyId == document.CompanyId, ct);
        if (company == null || !tenantActive || vendor == null ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(vendor.Email ?? string.Empty))),
                document.EmailSha256, StringComparison.Ordinal))
            return BadRequest(new { error = "The supplier registration is no longer valid." });
        setting.Value = JsonSerializer.Serialize(document with
        {
            Status = "Verified",
            VerifiedAtUtc = DateTime.UtcNow
        }, JsonOptions);
        _db.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = document.CompanyId, UserId = null,
            Action = "Vendor.SelfRegistrationEmailVerified", Module = "Procurement",
            EntityType = nameof(Vendor), EntityId = vendor.Id,
            AfterValueJson = JsonSerializer.Serialize(new { vendor.Code, EmailSha256 = document.EmailSha256, Status = "Verified" }, JsonOptions)
        });
        await _db.SaveChangesAsync(ct);
        return Ok(new { status = "Verified", message = "Email ownership verified. Supplier eligibility remains pending independent approval." });
    }

    [HttpPost("registrations/resend-verification")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> ResendSupplierRegistrationVerification(
        ResendVendorRegistrationVerificationRequest request, CancellationToken ct)
    {
        if (request.RegistrationId == Guid.Empty || string.IsNullOrWhiteSpace(request.Email) ||
            request.Email.Trim().Length > 254)
            return BadRequest(new { error = "A registration identifier and email address are required." });
        using var systemAccess = _db.SystemAccessScope("vendor portal: resend supplier email verification");
        var vendor = await _db.Vendors.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Id == request.RegistrationId && x.Code.StartsWith("SELF-") &&
                 x.Email != null && x.Email.ToUpper() == request.Email.Trim().ToUpper(), ct);
        if (vendor != null && !vendor.IsApproved)
        {
            var company = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(
                x => x.Id == vendor.CompanyId && x.IsActive && x.TenantId.HasValue, ct);
            var tenantActive = company != null && await _db.CustomerOrganisations.IgnoreQueryFilters()
                .AnyAsync(x => x.Id == company.TenantId && x.IsActive, ct);
            if (!tenantActive) return Accepted(new { message = "If the registration is eligible for verification, a new email will be sent." });
            var setting = await _db.CompanySettings.IgnoreQueryFilters().SingleOrDefaultAsync(
                x => x.CompanyId == vendor.CompanyId &&
                     x.Key == RegistrationVerificationKeyPrefix + vendor.Id.ToString("N"), ct);
            if (setting != null)
            {
                VendorRegistrationEmailVerificationDocument? current = null;
                try { current = JsonSerializer.Deserialize<VendorRegistrationEmailVerificationDocument>(setting.Value, JsonOptions); }
                catch (JsonException) { }
                if (current?.Status != "Verified")
                {
                    var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
                        .Replace("+", "-").Replace("/", "_").TrimEnd('=');
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
                    var next = new VendorRegistrationEmailVerificationDocument(1, vendor.Id, vendor.CompanyId,
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(vendor.Email!))),
                        hash, DateTime.UtcNow.AddHours(24), "Pending", null);
                    setting.Value = JsonSerializer.Serialize(next, JsonOptions);
                    await _db.SaveChangesAsync(ct);
                    if (_email != null)
                    {
                        try { await _email.SendAsync(vendor.Email!, "Verify your supplier registration",
                            $"Submit this one-time supplier email-verification token at the supplier portal: {token}. It expires in 24 hours.", ct); }
                        catch { /* Do not disclose registration existence or email delivery details. */ }
                    }
                }
            }
        }
        return Accepted(new { message = "If the registration is eligible for verification, a new email will be sent." });
    }

    [HttpPost("invitations")]
    [HasPermission(Permissions.PublicSectorTendersAward)]
    public async Task<IActionResult> CreateInvitation(
        CreateVendorPortalInvitationRequest request, CancellationToken ct)
    {
        if (request.TenderNoticeId == Guid.Empty || request.VendorId == Guid.Empty ||
            request.ValidityHours is < 1 or > 168)
            return BadRequest(new { error = "A tender, vendor and invitation validity between 1 and 168 hours are required." });

        var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
            x.CompanyId == CompanyId && x.Id == request.TenderNoticeId, ct);
        if (tender == null) return NotFound(new { error = "Tender not found in this company." });
        if (tender.Status != TenderStatus.Open || tender.SubmissionDeadline <= DateTime.UtcNow)
            return Conflict(new { error = "Vendor access can only be issued for an open tender whose deadline has not passed." });

        var vendor = await _db.Vendors.SingleOrDefaultAsync(x =>
            x.CompanyId == CompanyId && x.Id == request.VendorId, ct);
        if (vendor == null) return NotFound(new { error = "Vendor not found in this company." });
        var eligibilityDate = DateTime.UtcNow.Date;
        if (!vendor.IsApproved || vendor.IsBlacklisted)
            return Conflict(new { error = "Only independently approved, non-blacklisted suppliers may receive tender portal invitations." });
        if (!vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < eligibilityDate ||
            !vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < eligibilityDate)
            return Conflict(new { error = "Current tax-clearance and company-registration validity are required before issuing supplier portal access." });
        if (string.IsNullOrWhiteSpace(vendor.Email))
            return Conflict(new { error = "The vendor has no registered email address. Verify the contact details before issuing portal access." });
        try { _ = new MailAddress(vendor.Email.Trim()); }
        catch (FormatException) { return Conflict(new { error = "The vendor's registered email address is invalid." }); }

        var company = await _db.Companies.SingleOrDefaultAsync(x => x.Id == CompanyId, ct);
        if (company?.TenantId == null)
            return Conflict(new { error = "The procuring company has no resolved tenant; portal access cannot be issued." });

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
        var now = DateTime.UtcNow;
        var expires = now.AddHours(request.ValidityHours);
        var key = InvitationKeyPrefix + hash;
        var document = new VendorPortalInvitationDocument(1, request.TenderNoticeId,
            request.VendorId, vendor.Email.Trim(), expires, "Issued", UserId, now,
            null, null, null, null, null, null, null);

        var setting = new CompanySetting
        {
            CompanyId = CompanyId,
            Key = key,
            Value = JsonSerializer.Serialize(document, JsonOptions),
            CreatedBy = UserId
        };
        var priorInvitations = await _db.CompanySettings.Where(x => x.CompanyId == CompanyId &&
            x.Key.StartsWith(InvitationKeyPrefix)).ToListAsync(ct);
        foreach (var priorSetting in priorInvitations)
        {
            try
            {
                var priorDocument = JsonSerializer.Deserialize<VendorPortalInvitationDocument>(priorSetting.Value, JsonOptions);
                if (priorDocument != null &&
                    priorDocument.Status is "Issued" or "Submitted" &&
                    priorDocument.TenderNoticeId == request.TenderNoticeId &&
                    priorDocument.VendorId == request.VendorId)
                {
                    priorSetting.Value = JsonSerializer.Serialize(priorDocument with
                    {
                        Status = "Revoked",
                        RevocationReason = "Superseded by a newly issued vendor portal invitation."
                    }, JsonOptions);
                }
            }
            catch (JsonException) { /* Preserve malformed historical settings for administrator review. */ }
        }
        _db.CompanySettings.Add(setting);
        await _db.SaveChangesAsync(ct);
        _auditPortalInvitation(UserId, request.TenderNoticeId, request.VendorId, expires);
        await _db.SaveChangesAsync(ct);

        var emailDispatchStatus = "NotConfigured";
        var portalBaseUrl = _configuration?["VendorPortal:BaseUrl"]?.TrimEnd('/');
        if (_email != null && !string.IsNullOrWhiteSpace(portalBaseUrl))
        {
            var body = $"You have been invited to submit a bid for {tender.TenderNo} — {tender.Title}. " +
                $"Open {portalBaseUrl}/vendor-portal and enter this one-time access token: {secret}. " +
                $"The token expires at {expires:O}. Do not forward it to another supplier.";
            try
            {
                emailDispatchStatus = await _email.SendAsync(vendor.Email.Trim(),
                    $"ApexERP tender invitation: {tender.TenderNo}", body, ct)
                    ? "AcceptedBySmtpRelay"
                    : "NotConfiguredOrRejected";
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                emailDispatchStatus = "DeliveryAttemptFailed";
            }
        }

        // Persist the dispatch outcome separately from invitation issuance. SMTP acceptance
        // proves relay hand-off only; it is never represented as delivery to the recipient mailbox.
        var dispatchAttemptedAt = emailDispatchStatus is "AcceptedBySmtpRelay" or "DeliveryAttemptFailed"
            ? DateTime.UtcNow : (DateTime?)null;
        var relayAcceptedAt = emailDispatchStatus == "AcceptedBySmtpRelay" ? dispatchAttemptedAt : null;
        var persistedInvitation = JsonSerializer.Deserialize<VendorPortalInvitationDocument>(setting.Value, JsonOptions)
            ?? document;
        setting.Value = JsonSerializer.Serialize(persistedInvitation with
        {
            EmailDispatchStatus = emailDispatchStatus,
            EmailDispatchAttemptedAtUtc = dispatchAttemptedAt,
            EmailRelayAcceptedAtUtc = relayAcceptedAt
        }, JsonOptions);
        _db.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = CompanyId,
            UserId = UserId,
            Action = "Procurement.VendorPortalInvitationEmailDispatchRecorded",
            Module = "PublicSector",
            EntityType = nameof(TenderNotice),
            EntityId = tender.Id,
            AfterValueJson = JsonSerializer.Serialize(new
            {
                VendorId = vendor.Id,
                Recipient = vendor.Email,
                Provider = "SMTP",
                Status = emailDispatchStatus,
                AttemptedAtUtc = dispatchAttemptedAt,
                RelayAcceptedAtUtc = relayAcceptedAt,
                FinalRecipientDeliveryConfirmed = false
            }, JsonOptions)
        });
        await _db.SaveChangesAsync(ct);

        // The secret is returned once to the authorised procurement officer. It is never stored
        // in plaintext. SMTP relay acceptance is not represented as final recipient delivery.
        return Ok(new
        {
            vendorId = vendor.Id,
            vendorName = vendor.Name,
            recipient = vendor.Email,
            tenderId = tender.Id,
            tenderNo = tender.TenderNo,
            accessToken = secret,
            expiresAtUtc = expires,
            emailDispatchStatus,
            tokenTransport = "One-time display; transmit through an approved secure channel."
        });
    }

    [HttpPost("documents")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [RequestSizeLimit(EvidenceService.MaxBytes + 4096)]
    public async Task<IActionResult> UploadBidDocument([FromForm] IFormFile file, CancellationToken ct)
    {
        var token = Request.Headers["X-Vendor-Portal-Token"].ToString();
        if (string.IsNullOrWhiteSpace(token))
            return Unauthorized(new { error = "Vendor portal token is required in X-Vendor-Portal-Token." });
        if (file == null || file.Length <= 0)
            return BadRequest(new { error = "Choose a bid document to upload." });
        if (file.Length > EvidenceService.MaxBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new { error = "Bid documents cannot exceed 5 MB." });
        if (_evidence == null)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "The evidence repository is not available." });

        using var systemAccess = _db.SystemAccessScope("vendor portal: upload tender-bound bid document");
        var context = await LoadInvitationAsync(token, ct);
        if (context == null)
            return Unauthorized(new { error = "Vendor portal invitation is invalid, expired, revoked or unavailable." });
        if (context.Invitation.Status != "Issued" || context.Tender.Status != TenderStatus.Open ||
            context.Tender.SubmissionDeadline <= DateTime.UtcNow)
            return Conflict(new { error = "The invitation is no longer eligible to upload a bid document." });

        await using var stream = new MemoryStream();
        await file.CopyToAsync(stream, ct);
        try
        {
            var stored = await _evidence.AttachVendorPortalAsync(context.CompanyId,
                context.Tender.Id, context.Vendor.Id, file.FileName,
                string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
                stream.ToArray(), context.Invitation.IssuedBy, ct);
            return Ok(new
            {
                evidenceReference = stored.Id.ToString(),
                sha256 = stored.Sha256.ToLowerInvariant(),
                sizeBytes = stored.SizeBytes,
                fileName = stored.FileName,
                integrity = "SHA-256 calculated by the server from stored bytes"
            });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet("tender")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> GetTender(CancellationToken ct)
    {
        var token = Request.Headers["X-Vendor-Portal-Token"].ToString();
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized(new { error = "Vendor portal token is required in X-Vendor-Portal-Token." });
        using var systemAccess = _db.SystemAccessScope("vendor portal: validate single-tender supplier invitation");
        var context = await LoadInvitationAsync(token, ct);
        if (context == null) return Unauthorized(new { error = "Vendor portal invitation is invalid, expired, revoked or unavailable." });

        var existingBid = await _db.TenderBids.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == context.CompanyId && x.TenderNoticeId == context.Invitation.TenderNoticeId &&
            x.VendorId == context.Invitation.VendorId, ct);
        return Ok(new
        {
            tenderId = context.Tender.Id,
            tenderNo = context.Tender.TenderNo,
            title = context.Tender.Title,
            specifications = context.Tender.Specifications,
            submissionDeadlineUtc = context.Tender.SubmissionDeadline,
            status = context.Tender.Status.ToString(),
            vendorId = context.Vendor.Id,
            vendorName = context.Vendor.Name,
            bidAlreadySubmitted = existingBid != null,
            submittedAtUtc = existingBid?.SubmittedAt,
            lateRejected = existingBid?.IsLateRejected ?? false
        });
    }

    [HttpPost("bids")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> SubmitBid(
        VendorPortalBidSubmissionRequest request, CancellationToken ct)
    {
        var token = Request.Headers["X-Vendor-Portal-Token"].ToString();
        if (string.IsNullOrWhiteSpace(token)) return Unauthorized(new { error = "Vendor portal token is required in X-Vendor-Portal-Token." });
        if (request.PriceAmount <= 0 || !Guid.TryParse(request.SubmissionEvidenceReference, out var evidenceId) ||
            !IsSha256(request.SubmissionDocumentSha256))
            return BadRequest(new { error = "A positive bid amount, uploaded evidence ID and server-generated SHA-256 digest are required." });

        using var systemAccess = _db.SystemAccessScope("vendor portal: submit a tender-bound supplier bid");
        var context = await LoadInvitationAsync(token, ct);
        if (context == null) return Unauthorized(new { error = "Vendor portal invitation is invalid, expired, revoked or unavailable." });

        var uploadedEvidence = await _db.AuditEvidenceReferences.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
            x.Id == evidenceId && x.CompanyId == context.CompanyId &&
            x.EntityType == nameof(TenderNotice) && x.EntityId == context.Tender.Id, ct);
        if (uploadedEvidence == null ||
            uploadedEvidence.Description != $"VENDOR-PORTAL-BID:{context.Vendor.Id:N}" ||
            uploadedEvidence.Content.Length == 0 ||
            uploadedEvidence.SizeBytes != uploadedEvidence.Content.LongLength)
            return BadRequest(new { error = "The bid document was not uploaded through this supplier invitation." });
        var actualDigest = Convert.ToHexString(SHA256.HashData(uploadedEvidence.Content)).ToLowerInvariant();
        if (!string.Equals(actualDigest, uploadedEvidence.Sha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actualDigest, request.SubmissionDocumentSha256, StringComparison.OrdinalIgnoreCase))
            return Conflict(new { error = "The uploaded bid document failed its stored-byte SHA-256 integrity check." });

        var evidence = new VendorBidSubmissionEvidence(1,
            uploadedEvidence.Id.ToString(), actualDigest);
        var evidenceJson = JsonSerializer.Serialize(evidence, JsonOptions);
        var existing = await _db.TenderBids.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
            x.CompanyId == context.CompanyId && x.TenderNoticeId == context.Invitation.TenderNoticeId &&
            x.VendorId == context.Invitation.VendorId, ct);
        if (existing != null)
        {
            if (existing.PriceAmount != request.PriceAmount || existing.Notes != evidenceJson)
                return Conflict(new { error = "This vendor has already submitted a different bid for this tender. The original submission is immutable." });
            await MarkSubmittedAsync(context, existing, evidenceJson, ct);
            return Ok(new { bidId = existing.Id, submittedAtUtc = existing.SubmittedAt, lateRejected = existing.IsLateRejected, replayed = true });
        }

        TenderBid bid;
        try
        {
            bid = await _tender.SubmitBidAsync(context.CompanyId, context.Invitation.TenderNoticeId,
                context.Invitation.VendorId, request.PriceAmount, ct, evidenceJson);
        }
        catch (InvalidOperationException ex)
        {
            // Recover an exact retry if the bid transaction committed but the invitation status
            // update was interrupted. A different payload is never replayed.
            existing = await _db.TenderBids.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
                x.CompanyId == context.CompanyId && x.TenderNoticeId == context.Invitation.TenderNoticeId &&
                x.VendorId == context.Invitation.VendorId, ct);
            if (existing == null || existing.PriceAmount != request.PriceAmount || existing.Notes != evidenceJson)
                return Conflict(new { error = ex.Message });
            bid = existing;
        }

        await MarkSubmittedAsync(context, bid, evidenceJson, ct);
        return Ok(new { bidId = bid.Id, submittedAtUtc = bid.SubmittedAt, lateRejected = bid.IsLateRejected, replayed = false });
    }

    private async Task<VendorPortalContext?> LoadInvitationAsync(string token, CancellationToken ct)
    {
        if (token.Length > 256) return null;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var setting = await _db.CompanySettings.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Key == InvitationKeyPrefix + hash, ct);
        if (setting == null) return null;
        VendorPortalInvitationDocument? invitation;
        try { invitation = JsonSerializer.Deserialize<VendorPortalInvitationDocument>(setting.Value, JsonOptions); }
        catch (JsonException) { return null; }
        if (invitation == null || invitation.SchemaVersion != 1 ||
            invitation.Status is not ("Issued" or "Submitted") ||
            invitation.ExpiresAtUtc <= DateTime.UtcNow) return null;

        var company = await _db.Companies.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Id == setting.CompanyId && x.IsActive && x.TenantId.HasValue, ct);
        if (company == null) return null;
        var tenant = await _db.CustomerOrganisations.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.Id == company.TenantId && x.IsActive, ct);
        if (tenant == null) return null;
        var vendor = await _db.Vendors.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.CompanyId == setting.CompanyId && x.Id == invitation.VendorId, ct);
        var tender = await _db.TenderNotices.IgnoreQueryFilters().SingleOrDefaultAsync(
            x => x.CompanyId == setting.CompanyId && x.Id == invitation.TenderNoticeId, ct);
        if (vendor == null || tender == null ||
            !string.Equals(vendor.Email?.Trim(), invitation.Email, StringComparison.OrdinalIgnoreCase))
            return null;
        if (invitation.Status == "Issued" &&
            (tender.Status != TenderStatus.Open || tender.SubmissionDeadline <= DateTime.UtcNow))
            return null;
        return new VendorPortalContext(setting, invitation, setting.CompanyId, company, vendor, tender);
    }

    private async Task MarkSubmittedAsync(
        VendorPortalContext context, TenderBid bid, string evidenceJson, CancellationToken ct)
    {
        if (bid.PriceAmount <= 0 || bid.Notes != evidenceJson)
            throw new InvalidOperationException("The stored bid does not match the vendor portal submission evidence.");
        context.Setting.Value = JsonSerializer.Serialize(context.Invitation with
        {
            Status = "Submitted",
            SubmittedBidId = bid.Id,
            SubmittedAtUtc = bid.SubmittedAt,
            SubmissionEvidenceSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidenceJson))).ToLowerInvariant()
        }, JsonOptions);
        await _db.SaveChangesAsync(ct);
    }

    private void _auditPortalInvitation(Guid actorId, Guid tenderId, Guid vendorId, DateTime expiresAt)
    {
        // The standard audit log is already tenant/company scoped. Do not write the bearer secret.
        _db.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = CompanyId,
            UserId = actorId,
            Action = "Procurement.VendorPortalInvitationIssued",
            Module = "PublicSector",
            EntityType = nameof(TenderNotice),
            EntityId = tenderId,
            AfterValueJson = JsonSerializer.Serialize(new { VendorId = vendorId, ExpiresAtUtc = expiresAt }, JsonOptions)
        });
    }

    private static bool IsSha256(string? value) =>
        value != null && value.Length == 64 && value.All(Uri.IsHexDigit);

    private sealed record VendorRegistrationEmailVerificationDocument(int SchemaVersion,
        Guid VendorId, Guid CompanyId, string EmailSha256, string TokenSha256, DateTime ExpiresAtUtc,
        string Status, DateTime? VerifiedAtUtc);
    private sealed record VendorPortalInvitationDocument(int SchemaVersion, Guid TenderNoticeId,
        Guid VendorId, string Email, DateTime ExpiresAtUtc, string Status, Guid IssuedBy,
        DateTime IssuedAtUtc, Guid? SubmittedBidId, DateTime? SubmittedAtUtc,
        string? SubmissionEvidenceSha256, string? RevocationReason,
        string? EmailDispatchStatus, DateTime? EmailDispatchAttemptedAtUtc,
        DateTime? EmailRelayAcceptedAtUtc);
    private sealed record VendorBidSubmissionEvidence(int SchemaVersion,
        string SubmissionEvidenceReference, string SubmissionDocumentSha256);
    private sealed record VendorPortalContext(CompanySetting Setting,
        VendorPortalInvitationDocument Invitation, Guid CompanyId, Company Company,
        Vendor Vendor, TenderNotice Tender);
}
