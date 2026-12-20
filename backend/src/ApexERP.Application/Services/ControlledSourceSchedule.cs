namespace ApexERP.Application.Services;

// Boundary for a source register resolved by the company-scoped persistence layer.
// Approval and source reconciliation must be established by that layer, not by API callers.
public sealed record ControlledScheduleRegister<T>(Guid CompanyId, Guid PolicyId,
    DateTime PeriodStart, DateTime PeriodEnd, string Status, Guid PreparedBy, Guid ApprovedBy,
    string SourceReference, string LedgerReconciliationReference, T Schedule);

public static class ControlledSourceSchedule
{
    public static TResult Execute<T, TResult>(ControlledScheduleRegister<T> register,
        Guid companyId, Guid approvedPolicyId, DateTime periodStart, DateTime periodEnd,
        Func<T, TResult> calculate)
    {
        if (register == null || companyId == Guid.Empty || approvedPolicyId == Guid.Empty ||
            register.CompanyId != companyId || register.PolicyId != approvedPolicyId ||
            periodStart.Date > periodEnd.Date || register.PeriodStart.Date != periodStart.Date ||
            register.PeriodEnd.Date != periodEnd.Date || register.Status != "Published" ||
            register.PreparedBy == Guid.Empty || register.ApprovedBy == Guid.Empty ||
            register.PreparedBy == register.ApprovedBy ||
            string.IsNullOrWhiteSpace(register.SourceReference) ||
            string.IsNullOrWhiteSpace(register.LedgerReconciliationReference) || register.Schedule == null)
            throw new InvalidOperationException("A company-scoped, independently approved, period-matched and ledger-reconciled source register is required.");
        return calculate(register.Schedule);
    }
}
