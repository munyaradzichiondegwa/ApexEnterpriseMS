using System.Text.Json;
using ApexERP.Infrastructure.Data;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record SourceRegisterDraft(string Framework, string Jurisdiction, string Topic,
    Guid PolicyId, DateTime Start, DateTime End, string Kind, string SourceReference,
    string LedgerReference, JsonElement Payload);
public sealed record CreditLossAllowanceRollForward(
    decimal OpeningAllowance, decimal WriteOffs, decimal Recoveries, decimal ForeignExchangeMovement,
    decimal ClosingAllowanceReported, string EvidenceReference);

public sealed record CreditLossRegisterInput(SourceScheduleBasis Basis, string Method, string ApprovalEvidence, IReadOnlyList<CreditLossExposure> Exposures)
{
    public CreditLossAllowanceRollForward? RollForward { get; init; }
    /// <summary>Explicitly confirms the entity assessed and found no in-scope receivable exposures.</summary>
    public bool NoExposurePopulationConfirmed { get; init; }
    /// <summary>Evidence reference supporting the documented nil-exposure assessment.</summary>
    public string? NoExposurePopulationEvidenceReference { get; init; }
}
public sealed record FrameworkSourceRegister(Guid Id, Guid CompanyId, SourceRegisterDraft Draft,
    string Status, Guid CreatedBy, DateTime CreatedAt, Guid? ReviewedBy, Guid? ApprovedBy,
    Guid? PublishedBy, DateTime? PublishedAt);

public sealed partial class FrameworkAccountingRuleService
{
    private static string RegisterPrefix(Guid company) => $"reporting.source-register.v1:{company:N}:";
    public async Task<IReadOnlyList<FrameworkSourceRegister>> ListSourceRegistersAsync(Guid company, CancellationToken ct = default)
    {
        var values = await _db.CompanySettings.AsNoTracking().Where(x => x.CompanyId == company &&
            x.Key.StartsWith(RegisterPrefix(company))).Select(x => x.Value).ToListAsync(ct);
        return values.Select(x => JsonSerializer.Deserialize<FrameworkSourceRegister>(x, JsonOptions))
            .Where(x => x != null && x.CompanyId == company).Cast<FrameworkSourceRegister>().ToArray();
    }

    private static void ValidateRegisterPayload(SourceRegisterDraft draft)
    {
        if (draft.Payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("A structured source schedule is required.");
        var basis = draft.Kind switch
        {
            "credit-loss" => (JsonSerializer.Deserialize<CreditLossRegisterInput>(draft.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Missing credit-loss schedule")).Basis,
            "leases" => (JsonSerializer.Deserialize<LeaseScheduleInput>(draft.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Missing lease schedule")).Basis,
            "income-tax" => (JsonSerializer.Deserialize<TaxScheduleInput>(draft.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Missing tax schedule")).Basis,
            "employee-benefits" => (JsonSerializer.Deserialize<ActuarialScheduleInput>(draft.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Missing actuarial schedule")).Basis,
            "fair-value" => (JsonSerializer.Deserialize<FairValueScheduleInput>(draft.Payload, JsonOptions)
                ?? throw new InvalidOperationException("Missing fair-value schedule")).Basis,
            _ => throw new InvalidOperationException("Unsupported source register kind.")
        };
        if (basis == null || basis.ApprovedPolicyRuleId != draft.PolicyId ||
            string.IsNullOrWhiteSpace(basis.Currency) || string.IsNullOrWhiteSpace(basis.MeasurementBasis) ||
            basis.SourceEvidenceReferences == null || basis.SourceEvidenceReferences.Count == 0 ||
            basis.SourceEvidenceReferences.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Source schedule must reference the selected policy.");
        GroupFinancialStatementPackService.RequireScheduleMovementRateEvidence(
            draft.Kind, draft.Payload, basis, draft.Start, draft.End);
        GroupFinancialStatementPackService.RequireScheduleMovementLedgerMappings(
            draft.Kind, draft.Payload, basis);
        bool valid = draft.Kind switch
        {
            "credit-loss" => ValidateCreditLossRegister(draft),
            "leases" => FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(draft.Payload.Deserialize<LeaseScheduleInput>(JsonOptions)!).Reconciled,
            "income-tax" => FrameworkSourceScheduleEngine.CalculateTaxSchedule(draft.Payload.Deserialize<TaxScheduleInput>(JsonOptions)!) is var t && t.CurrentTaxReconciled && t.DeferredTaxEvidenceComplete,
            "employee-benefits" => FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(draft.Payload.Deserialize<ActuarialScheduleInput>(JsonOptions)!).Reconciled,
            "fair-value" => FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(draft.Payload.Deserialize<FairValueScheduleInput>(JsonOptions)!).Reconciled,
            _ => false
        };
        if (!valid) throw new InvalidOperationException("Source schedule does not reconcile.");
        var closingAmounts = ResolveClosingAmounts(draft);
        ScheduleLedgerReconciliation.ValidateMappings(basis.LedgerMappings, closingAmounts);
    }

    private static (string Caption, decimal Amount)[] ResolveClosingAmounts(SourceRegisterDraft draft) =>
        draft.Kind switch
        {
            "credit-loss" => new[]
            {
                ($"Credit loss allowance ({draft.Framework}/{draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Method})",
                    FrameworkCreditLossModel.Calculate(new CreditLossModelPolicy(draft.PolicyId, draft.Framework,
                        draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Method,
                        draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.ApprovalEvidence),
                        draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Exposures).Allowance)
            },
            "leases" => LeaseClosingAmounts(draft),
            "income-tax" => TaxClosingAmounts(draft),
            "employee-benefits" => ActuarialClosingAmounts(draft),
            "fair-value" => FairValueClosingAmounts(draft),
            _ => throw new InvalidOperationException("Unsupported source schedule.")
        };

    private static (string Caption, decimal Amount)[] LeaseClosingAmounts(SourceRegisterDraft draft)
    {
        var result = FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(
            draft.Payload.Deserialize<LeaseScheduleInput>(JsonOptions)!);
        return new[] { ("Lease liability closing", result.CalculatedLiability),
            ("Right-of-use asset closing", result.CalculatedRightOfUseAsset) };
    }

    private static (string Caption, decimal Amount)[] TaxClosingAmounts(SourceRegisterDraft draft)
    {
        var result = FrameworkSourceScheduleEngine.CalculateTaxSchedule(
            draft.Payload.Deserialize<TaxScheduleInput>(JsonOptions)!);
        var balances = new List<(string Caption, decimal Amount)>
        {
            ("Current tax payable closing", result.CurrentTaxPayableClosing)
        };
        if (result.CurrentTaxReceivableClosing != 0m)
            balances.Add(("Current tax receivable closing", result.CurrentTaxReceivableClosing));
        return balances.Concat(result.DeferredTax.SelectMany(t => new[]
            {
                ($"Deferred tax asset {t.Jurisdiction}/{t.TaxAuthority}", t.NetDeferredTaxAsset),
                ($"Deferred tax liability {t.Jurisdiction}/{t.TaxAuthority}", t.DeferredTaxLiability)
            })).ToArray();
    }

    private static (string Caption, decimal Amount)[] ActuarialClosingAmounts(SourceRegisterDraft draft)
    {
        var result = FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(
            draft.Payload.Deserialize<ActuarialScheduleInput>(JsonOptions)!);
        return new[] { ("Defined benefit obligation closing", result.CalculatedObligation),
            ("Plan assets closing", result.CalculatedPlanAssets) };
    }

    private static (string Caption, decimal Amount)[] FairValueClosingAmounts(SourceRegisterDraft draft)
    {
        var result = FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(
            draft.Payload.Deserialize<FairValueScheduleInput>(JsonOptions)!);
        return new[]
        {
            ("Fair value hierarchy level 1 assets", result.LevelOneAssets),
            ("Fair value hierarchy level 1 liabilities", result.LevelOneLiabilities),
            ("Fair value hierarchy level 2 assets", result.LevelTwoAssets),
            ("Fair value hierarchy level 2 liabilities", result.LevelTwoLiabilities),
            ("Fair value hierarchy level 3 assets", result.LevelThreeAssets),
            ("Fair value hierarchy level 3 liabilities", result.LevelThreeLiabilities)
        };
    }

    public async Task<FrameworkSourceRegister> CreateSourceRegisterAsync(Guid company, Guid actor,
        SourceRegisterDraft draft, CancellationToken ct = default)
    {
        if (company == Guid.Empty || actor == Guid.Empty || draft.PolicyId == Guid.Empty ||
            draft.Start.Date > draft.End.Date || string.IsNullOrWhiteSpace(draft.SourceReference) ||
            string.IsNullOrWhiteSpace(draft.LedgerReference))
            throw new InvalidOperationException("Company, actor, period, policy and source/ledger evidence are required.");
        draft = draft with { Framework = NormalizeFramework(draft.Framework),
            Jurisdiction = NormalizeJurisdiction(draft.Jurisdiction), Topic = NormalizeTopic(draft.Topic),
            Start = draft.Start.Date, End = draft.End.Date };
        ValidateRegisterPayload(draft);
        await RequireRegisterPolicyAsync(company, draft, ct);
        var item = new FrameworkSourceRegister(Guid.NewGuid(), company, draft, "Draft", actor,
            DateTime.UtcNow, null, null, null, null);
        await _db.InTransactionAsync(async token =>
        {
            _db.CompanySettings.Add(new CompanySetting { CompanyId = company,
                Key = RegisterPrefix(company) + item.Id.ToString("N"), Value = JsonSerializer.Serialize(item, JsonOptions) });
            _audit.Record(company, actor, "SourceRegister.DraftCreated", "Reporting",
                nameof(FrameworkSourceRegister), item.Id, null, new { draft.Kind, draft.PolicyId });
            await _db.SaveChangesAsync(token);
        }, ct);
        return item;
    }

    private static bool ValidateCreditLossRegister(SourceRegisterDraft draft)
    {
        var input = draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)
            ?? throw new InvalidOperationException("Missing credit-loss schedule.");
        if (input.Exposures == null ||
            (input.Exposures.Count == 0 &&
                (!input.NoExposurePopulationConfirmed ||
                 string.IsNullOrWhiteSpace(input.NoExposurePopulationEvidenceReference) ||
                 !input.Basis.SourceEvidenceReferences.Contains(
                     input.NoExposurePopulationEvidenceReference, StringComparer.Ordinal))) ||
            (input.Exposures.Count > 0 && input.NoExposurePopulationConfirmed) ||
            input.Exposures.Any(x => !string.Equals(x.Currency, input.Basis.Currency, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(x.MeasurementEvidence) ||
                !input.Basis.SourceEvidenceReferences.Contains(x.MeasurementEvidence, StringComparer.Ordinal)))
            throw new InvalidOperationException("Every credit-loss exposure must use the register currency and resolve its measurement evidence to the controlled source register; an empty population requires an independently evidenced nil-exposure assessment.");
        var measured = FrameworkCreditLossModel.Calculate(new CreditLossModelPolicy(draft.PolicyId, draft.Framework,
            input.Method, input.ApprovalEvidence), input.Exposures);
        _ = FrameworkCreditLossModel.ReconcileAllowanceRollForward(
            input.RollForward, measured.Allowance, input.Basis.SourceEvidenceReferences);
        return true;
    }

    public static bool IsCreditLossPolicyMethodConsistent(
        string framework, string topic, string treatmentCode, string method) =>
        FrameworkCreditLossModel.IsSupported(framework, topic, treatmentCode) &&
        string.Equals(method, FrameworkCreditLossModel.MethodFor(framework, treatmentCode), StringComparison.Ordinal);

    private async Task RequireRegisterPolicyAsync(Guid company, SourceRegisterDraft draft, CancellationToken ct)
    {
        var rules = await ListAsync(company, draft.Jurisdiction, draft.Framework, draft.Topic, ct);
        if (!rules.Any(x => x.RuleId == draft.PolicyId && x.Status == "Published" &&
            x.EffectiveFrom.Date <= draft.Start.Date && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= draft.End.Date)))
            throw new InvalidOperationException("A published company policy effective throughout the period is required.");
        if (draft.Kind == "credit-loss")
        {
            var input = draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)
                ?? throw new InvalidOperationException("Missing credit-loss schedule.");
            var policy = rules.SingleOrDefault(x => x.RuleId == draft.PolicyId && x.Status == "Published");
            var treatment = policy?.ExecutableTreatmentCode ?? "";
            if (policy == null || !IsCreditLossPolicyMethodConsistent(
                draft.Framework, draft.Topic, treatment, input.Method))
                throw new InvalidOperationException("The published policy treatment and source-register ECL method must match the registered framework-specific method.");
        }
        if (draft.Topic != (draft.Kind == "credit-loss" ? "financial-instruments" : draft.Kind))
            throw new InvalidOperationException("Register kind must match its accounting policy topic.");
    }

    public async Task<FrameworkSourceRegister> AdvanceSourceRegisterAsync(Guid company, Guid id, Guid actor,
        string next, CancellationToken ct = default)
    {
        if (company == Guid.Empty || id == Guid.Empty || actor == Guid.Empty)
            throw new InvalidOperationException("Company, register and actor are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"source-register:{company:N}:{id:N}", token);
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == company &&
                x.Key == RegisterPrefix(company) + id.ToString("N"), token)
                ?? throw new InvalidOperationException("Source register not found.");
            var item = JsonSerializer.Deserialize<FrameworkSourceRegister>(setting.Value, JsonOptions)
                ?? throw new InvalidOperationException("Invalid source register.");
            if (item.CompanyId != company || actor == item.CreatedBy || actor == item.ReviewedBy ||
                actor == item.ApprovedBy || actor == item.PublishedBy)
                throw new InvalidOperationException("Independent actors are required.");
            await RequireRegisterPolicyAsync(company, item.Draft, token);
            ValidateRegisterPayload(item.Draft);
            var movementBasis = item.Draft.Kind switch
            {
                "credit-loss" => item.Draft.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Basis,
                "leases" => item.Draft.Payload.Deserialize<LeaseScheduleInput>(JsonOptions)!.Basis,
                "income-tax" => item.Draft.Payload.Deserialize<TaxScheduleInput>(JsonOptions)!.Basis,
                "employee-benefits" => item.Draft.Payload.Deserialize<ActuarialScheduleInput>(JsonOptions)!.Basis,
                "fair-value" => item.Draft.Payload.Deserialize<FairValueScheduleInput>(JsonOptions)!.Basis,
                _ => throw new InvalidOperationException("Unsupported source register kind.")
            };
            var updated = (item.Status, next) switch
            {
                ("Draft", "Reviewed") => item with { Status = next, ReviewedBy = actor },
                ("Reviewed", "Approved") => item with { Status = next, ApprovedBy = actor },
                ("Approved", "Published") => item with { Status = next, PublishedBy = actor, PublishedAt = DateTime.UtcNow },
                _ => throw new InvalidOperationException("Invalid source register transition.")
            };
            if (next == "Published")
            {
                var closingAmounts = ResolveClosingAmounts(item.Draft);
                await GroupFinancialStatementPackService.RequireScheduleLedgerBalancesAsync(
                    _db, company, item.Draft.End, movementBasis, closingAmounts, token);
                await GroupFinancialStatementPackService.RequireScheduleMovementLedgerBalancesAsync(
                    _db, company, item.Draft.Start, item.Draft.End, item.Draft.Kind,
                    item.Draft.Payload, movementBasis, token);
                if (item.Draft.Kind == "income-tax")
                    await GroupFinancialStatementPackService.RequireIncomeTaxCashCounterpartEvidenceAsync(
                        _db, company, item.Draft.Start, item.Draft.End,
                        item.Draft.Payload, movementBasis, token);
            }
            if (next == "Published")
            {
                await _db.AcquireTransactionLockAsync($"source-register-period:{company:N}:{item.Draft.PolicyId:N}:{item.Draft.Kind}", token);
                var existing = await ListSourceRegistersAsync(company, token);
                if (existing.Any(x => x.Id != id && x.Status == "Published" && x.Draft.PolicyId == item.Draft.PolicyId &&
                    x.Draft.Kind == item.Draft.Kind && x.Draft.Start.Date <= item.Draft.End.Date && item.Draft.Start.Date <= x.Draft.End.Date))
                    throw new InvalidOperationException("A published source register already covers this period.");
            }
            setting.Value = JsonSerializer.Serialize(updated, JsonOptions);
            _audit.Record(company, actor, "SourceRegister." + next, "Reporting", nameof(FrameworkSourceRegister),
                id, new { item.Status }, new { updated.Status });
            await _db.SaveChangesAsync(token);
            return updated;
        }, ct);
    }
}

public sealed partial class FrameworkAccountingRuleService
{
    public async Task<IReadOnlyList<FrameworkSourceRegister>> ListGroupSourceRegistersAsync(
        Guid root, Guid entity, string jurisdiction, string framework, CancellationToken ct = default)
    {
        // Reuse the group policy reader's descendant and tenant-boundary validation.
        await ListGroupEntityPoliciesAsync(root, entity, jurisdiction, framework, null, ct);
        using (_db.CrossTenantScope())
        {
            var values = await _db.CompanySettings.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == entity && x.Key.StartsWith(RegisterPrefix(entity)))
                .Select(x => x.Value).ToListAsync(ct);
            return values.Select(x => JsonSerializer.Deserialize<FrameworkSourceRegister>(x, JsonOptions))
                .Where(x => x != null && x.CompanyId == entity).Cast<FrameworkSourceRegister>().ToArray();
        }
    }

    public static object ExecutePublishedRegister(FrameworkSourceRegister register, FrameworkAccountingPolicyRule policy,
        Guid company, DateTime start, DateTime end)
    {
        if (register.CompanyId != company || register.Draft.PolicyId != policy.RuleId ||
            policy.CompanyId != company || policy.Status != "Published" || !policy.ApprovedBy.HasValue ||
            !policy.PublishedAt.HasValue || policy.FrameworkCode != register.Draft.Framework ||
            policy.JurisdictionCode != register.Draft.Jurisdiction || policy.TopicCode != register.Draft.Topic ||
            policy.EffectiveFrom.Date > start.Date || (policy.EffectiveTo.HasValue && policy.EffectiveTo.Value.Date < end.Date) ||
            !register.PublishedBy.HasValue ||
            !register.ReviewedBy.HasValue || !register.ApprovedBy.HasValue ||
            new[] { register.CreatedBy, register.ReviewedBy.Value, register.ApprovedBy.Value, register.PublishedBy.Value }
                .Any(x => x == Guid.Empty) ||
            new[] { register.CreatedBy, register.ReviewedBy.Value, register.ApprovedBy.Value, register.PublishedBy.Value }.Distinct().Count() != 4)
            throw new InvalidOperationException("Published company policy and independently approved source register required.");
        var d = register.Draft;
        if (d.Kind == "credit-loss")
        {
            var input = d.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)
                ?? throw new InvalidOperationException("Missing credit-loss schedule.");
            if (!IsCreditLossPolicyMethodConsistent(policy.FrameworkCode, policy.TopicCode,
                policy.ExecutableTreatmentCode ?? "", input.Method))
                throw new InvalidOperationException("The published policy does not authorize this credit-loss register method.");
        }
        ValidateRegisterPayload(d);
        var basis = new ControlledScheduleRegister<SourceRegisterDraft>(company, d.PolicyId, d.Start, d.End,
            register.Status, register.CreatedBy, register.ApprovedBy.Value, d.SourceReference, d.LedgerReference, d);
        return ControlledSourceSchedule.Execute(basis, company, policy.RuleId, start, end, x => x.Kind switch
        {
            "credit-loss" => (object)FrameworkCreditLossModel.Calculate(new CreditLossModelPolicy(policy.RuleId,
                policy.FrameworkCode, x.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Method,
                x.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.ApprovalEvidence),
                x.Payload.Deserialize<CreditLossRegisterInput>(JsonOptions)!.Exposures),
            "leases" => (object)FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(x.Payload.Deserialize<LeaseScheduleInput>(JsonOptions)!),
            "income-tax" => FrameworkSourceScheduleEngine.CalculateTaxSchedule(x.Payload.Deserialize<TaxScheduleInput>(JsonOptions)!),
            "employee-benefits" => FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(x.Payload.Deserialize<ActuarialScheduleInput>(JsonOptions)!),
            "fair-value" => FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(x.Payload.Deserialize<FairValueScheduleInput>(JsonOptions)!),
            _ => throw new InvalidOperationException("Unsupported source schedule.")
        });
    }
}
