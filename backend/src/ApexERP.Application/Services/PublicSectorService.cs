using System.Security.Cryptography;
using System.Text;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record BudgetUtilization(Guid FundCentreId, string Code, string Name, decimal Appropriation,
        decimal Commitments, decimal Actuals, decimal Available, decimal PercentUtilised, bool OverNinetyPercent);
    public record PublicSectorExpenditureLine(Guid FundCentreId, string Code, string Name,
        FundCentreLevel Level, Guid? ParentId, string? ParentCode, string? ParentName,
        decimal Appropriation, decimal CarriedForward, decimal TotalBudget,
        decimal CommittedToDate, decimal RealisedAgainstCommitments, decimal OutstandingCommitments,
        decimal PostedActuals, decimal ActualVariance, decimal ActualVariancePercent,
        decimal AvailableBudget, decimal PercentUtilised, decimal LapsedAmount, bool IsClosed);
    public record YearEndCloseResult(Guid FundCentreId, decimal UnexpendedBalance, decimal CarriedForward, decimal Lapsed, Guid? NewFundCentreId);
    public record CreateBudgetExecutionActualResult(Guid Id, string SourceReference, decimal Amount, string Currency,
        PublicSectorBudgetActualEventKind EventKind, PublicSectorBudgetActualStatus Status);
    public record PublicSectorBudgetVarianceLine(Guid FundCentreId, string FundCentreCode, string FundCentreName,
        int FinancialYear, Guid GlAccountId, string AccountCode, string AccountName,
        Guid? CostCentreId, string? CostCentreCode, string? CostCentreName,
        decimal ApprovedBudget, decimal PostedActuals, decimal Variance, decimal VariancePercent)
    {
        public bool HasApprovedBudget { get; init; }
    }
    public record PublicSectorCommitmentReconciliationLine(
        Guid CommitmentId, Guid PurchaseOrderId, string PurchaseOrderNumber, string Status,
        decimal CommitmentAmount, decimal AggregateRealisedAmount, decimal LedgerAmount,
        decimal LedgerRealisedAmount, decimal LedgerOutstandingAmount, decimal PostedApInvoiceAmount,
        decimal AmountVariance, decimal RealisedVariance, decimal OutstandingVariance,
        decimal InvoiceVariance, bool Reconciled, IReadOnlyList<string> Exceptions);
    public record PublicSectorFundCentreReconciliation(
        Guid FundCentreId, string FundCentreCode, string FundCentreName, int FinancialYear,
        decimal Appropriation, decimal CarriedForward, decimal TotalBudget,
        decimal OutstandingCommitments, decimal PostedGlActuals, decimal AvailableBudget,
        decimal PercentUtilised, IReadOnlyList<PublicSectorCommitmentReconciliationLine> Commitments,
        IReadOnlyList<string> Exceptions, bool Reconciled);


    /// <summary>
    /// PRD Module 16 (Public Sector & Government): Vote/Program/Sub-Program fund hierarchy with
    /// commitment (encumbrance) accounting. Commitments are tracked as a budgetary-control ledger
    /// separate from the double-entry GL (the standard approach -- encumbrances are not GAAP/IFRS
    /// balance sheet transactions, they are an internal appropriation-control mechanism), so
    /// Available Budget = Appropriation - Commitments - Actuals is always computable in real time
    /// without risking the integrity of the real accounting ledger.
    /// </summary>
    public class PublicSectorService
    {
        private readonly ApexErpDbContext _db;
        private readonly AuditService _audit;
        private readonly CashFlowStatementService? _cashFlow;

        public PublicSectorService(ApexErpDbContext db, AuditService audit)
            : this(db, audit, null) { }

        public PublicSectorService(ApexErpDbContext db, AuditService audit, CashFlowStatementService? cashFlow)
        {
            _db = db;
            _audit = audit;
            _cashFlow = cashFlow;
        }


        public sealed record BudgetVersionLineInput(Guid FundCentreId, Guid GlAccountId, Guid? CostCentreId,
            string Description, string ClassificationCode, decimal Amount, string? NoteReference = null,
            string? TreasuryClassificationCode = null);
        public sealed record BudgetComparisonLine(int LineNumber, string Description, string FundCentreCode,
            string FundCentreName, string FundCentreLevel, string CostCentreCode, string CostCentreName,
            string AccountCode, string AccountName, string AccountType, string ClassificationCode,
            string? TreasuryClassificationCode, string? NoteReference,
            decimal OriginalBudget, decimal? FinalBudget, decimal? ActualOnComparableBasis,
            decimal? Variance, decimal? VariancePercent, string? OriginalToFinalExplanation,
            Guid BudgetVersionLineId);
        public sealed record BudgetFinancialStatementReconciliation(bool Required, bool Complete, string Message,
            decimal? ComparableRevenueActual, decimal RevenueAdjustment, decimal? FinancialStatementRevenueActual,
            bool RevenueCovered, decimal? ComparableExpenseActual, decimal ExpenseAdjustment,
            decimal? FinancialStatementExpenseActual, bool ExpenseCovered);
        public sealed record BudgetAutomaticReconciliationCandidate(PublicSectorBudgetReconciliationType Type,
            string StatementSection, decimal ExpectedAdjustment, string Explanation,
            string SourceFingerprint, DateTime CalculatedAt);
        public sealed record ModifiedCashDisclosureLine(Guid PolicyId, string PolicyReference,
            string SourceEventKind, DateTime EventDate, decimal SignedAmount, string Currency,
            Guid BudgetVersionLineId, string BudgetLineDescription, string EvidenceReference);

        public sealed record BudgetComparisonReport(Guid OriginalBudgetVersionId, Guid? FinalBudgetVersionId,
            int FinancialYear, string Currency, string AccountingBasis, string ClassificationBasis,
            string EntityScope, string FinancialStatementEntityScope, DateTime PeriodStart, DateTime PeriodEnd,
            DateTime StatementPeriodStart, DateTime StatementPeriodEnd, bool FinalBudgetAvailable,
            bool ComparableActualsAvailable, string ComparabilityMessage,
            IReadOnlyList<BudgetComparisonLine> Lines,
            IReadOnlyList<PublicSectorBudgetReconciliation> Reconciliations,
            IReadOnlyList<BudgetAutomaticReconciliationCandidate> AutomaticReconciliationCandidates,
            IReadOnlyList<PublicSectorBudgetVarianceExplanation> VarianceExplanations,
            bool VarianceExplanationsComplete, bool OriginalToFinalExplanationsComplete,
            BudgetFinancialStatementReconciliation FinancialStatementReconciliation)
        {
            public IReadOnlyList<ModifiedCashDisclosureLine> ModifiedCashDisclosures { get; init; } =
                Array.Empty<ModifiedCashDisclosureLine>();
        }

        public async Task<PublicSectorBudgetVersion> CreateBudgetVersionAsync(Guid companyId, int financialYear,
            PublicSectorBudgetVersionKind kind, string currency, AccountingBasis accountingBasis,
            string classificationBasis, string entityScope, DateTime periodStart, DateTime periodEnd,
            string authorityReference, string? amendmentReason, IReadOnlyCollection<BudgetVersionLineInput> lines,
            Guid actorId, CancellationToken ct = default,
            PublicSectorBudgetAmendmentNature? amendmentNature = null)
        {
            return await _db.InTransactionAsync(async token =>
            {
                // Global lock order: company accounting configuration before module/document locks.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // Serialize the existence check and version-number allocation. Two concurrent
                // submissions must not both create the original version or allocate the same revision.
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-version:{companyId:N}:{financialYear}:{kind}", token);

            if (financialYear < 2000 || financialYear > 2200 || periodStart >= periodEnd ||
                periodStart.Year > financialYear || periodEnd.Year < financialYear ||
                string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3 ||
                string.IsNullOrWhiteSpace(classificationBasis) || string.IsNullOrWhiteSpace(entityScope) ||
                string.IsNullOrWhiteSpace(authorityReference) || lines.Count == 0)
                throw new InvalidOperationException("A valid reporting year, period, currency, classification, entity scope, authority reference and at least one budget line are required.");
            if (kind == PublicSectorBudgetVersionKind.Revised &&
                (string.IsNullOrWhiteSpace(amendmentReason) || !amendmentNature.HasValue ||
                 !Enum.IsDefined(amendmentNature.Value)))
                throw new InvalidOperationException("A revised budget requires both an explanation and a classification stating whether changes are reallocations within the budget, other authorised factors, or a mixture.");
            if (kind == PublicSectorBudgetVersionKind.Original && amendmentNature.HasValue)
                throw new InvalidOperationException("An original budget cannot carry an amendment nature.");
            if (lines.Any(x => x.Amount < 0 || string.IsNullOrWhiteSpace(x.Description) || string.IsNullOrWhiteSpace(x.ClassificationCode)))
                throw new InvalidOperationException("Budget lines require non-negative amounts, descriptions and GL SubType classification codes.");
            var requiresTreasuryClassification =
                classificationBasis.Contains("ZFRM", StringComparison.OrdinalIgnoreCase) ||
                classificationBasis.Contains("Zimbabwe Financial Reporting Manual", StringComparison.OrdinalIgnoreCase);
            if (requiresTreasuryClassification && lines.Any(x => string.IsNullOrWhiteSpace(x.TreasuryClassificationCode)))
                throw new InvalidOperationException("A ZFRM Appendix 5 Treasury classification is required for every budget line.");

            var originalExists = await _db.PublicSectorBudgetVersions.AnyAsync(x =>
                x.CompanyId == companyId && x.FinancialYear == financialYear &&
                x.Kind == PublicSectorBudgetVersionKind.Original &&
                x.Status != PublicSectorBudgetVersionStatus.Rejected, token);
            if (kind == PublicSectorBudgetVersionKind.Original && originalExists)
                throw new InvalidOperationException("Only one original budget version is permitted for a company and financial year.");
            if (kind == PublicSectorBudgetVersionKind.Revised && !await _db.PublicSectorBudgetVersions.AnyAsync(x =>
                x.CompanyId == companyId && x.FinancialYear == financialYear &&
                x.Kind == PublicSectorBudgetVersionKind.Original && x.Status == PublicSectorBudgetVersionStatus.Approved, token))
                throw new InvalidOperationException("A revised budget can only be created after the original budget has been approved.");

            var duplicateDimension = lines.GroupBy(x =>
                $"{x.FundCentreId:N}|{x.GlAccountId:N}|{x.CostCentreId?.ToString("N") ?? "none"}|{x.ClassificationCode.Trim()}",
                StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
            if (duplicateDimension)
                throw new InvalidOperationException("A budget version cannot contain duplicate fund centre, account, cost centre and classification dimensions.");

            var versionNumber = (await _db.PublicSectorBudgetVersions
                .Where(x => x.CompanyId == companyId && x.FinancialYear == financialYear && x.Kind == kind)
                .Select(x => (int?)x.VersionNumber).MaxAsync(token) ?? 0) + 1;

            foreach (var line in lines)
            {
                if (!await _db.FundCentres.AnyAsync(x => x.Id == line.FundCentreId &&
                    x.CompanyId == companyId && x.FinancialYear == financialYear, token))
                    throw new InvalidOperationException("Every budget line must reference a fund centre in the same company and financial year.");
                var account = await _db.GlAccounts.FirstOrDefaultAsync(x => x.Id == line.GlAccountId &&
                    x.CompanyId == companyId && x.IsActive &&
                    (x.Type == GlAccountType.Income || x.Type == GlAccountType.Expense ||
                     (accountingBasis == AccountingBasis.Cash &&
                      (x.CashFlowCategory == CashFlowCategory.Operating ||
                       x.CashFlowCategory == CashFlowCategory.Investing ||
                       x.CashFlowCategory == CashFlowCategory.Financing))), token)
                    ?? throw new InvalidOperationException("Budget lines must map to an active income/expense GL account, or for cash-basis budgets an active account classified to operating, investing or financing cash flows, in the same company.");
                if (string.IsNullOrWhiteSpace(account.SubType) ||
                    !string.Equals(account.SubType.Trim(), line.ClassificationCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Each GL SubType classification code must match the selected GL account's configured SubType classification.");
                if (requiresTreasuryClassification &&
                    account.Type != GlAccountType.Income && account.Type != GlAccountType.Expense)
                    throw new InvalidOperationException("ZFRM Appendix 5 budget lines must map to income or expense GL accounts.");
                if (line.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == line.CostCentreId.Value && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("A budget line references an inactive or foreign cost centre.");
            }

            var version = new PublicSectorBudgetVersion
            {
                CompanyId = companyId, FinancialYear = financialYear, VersionNumber = versionNumber,
                Kind = kind, Currency = currency.Trim().ToUpperInvariant(), AccountingBasis = accountingBasis,
                ClassificationBasis = classificationBasis.Trim(), EntityScope = entityScope.Trim(),
                PeriodStart = periodStart, PeriodEnd = periodEnd, AuthorityReference = authorityReference.Trim(),
                AmendmentReason = amendmentReason?.Trim(), AmendmentNature = amendmentNature, CreatedBy = actorId,
                Lines = lines.Select((line, index) => new PublicSectorBudgetVersionLine
                {
                    CompanyId = companyId, FundCentreId = line.FundCentreId, GlAccountId = line.GlAccountId,
                    CostCentreId = line.CostCentreId, LineNumber = index + 1, Description = line.Description.Trim(),
                    ClassificationCode = line.ClassificationCode.Trim(),
                    TreasuryClassificationCode = string.IsNullOrWhiteSpace(line.TreasuryClassificationCode)
                        ? null : line.TreasuryClassificationCode.Trim(),
                    NoteReference = string.IsNullOrWhiteSpace(line.NoteReference) ? null : line.NoteReference.Trim(),
                    Amount = line.Amount, CreatedBy = actorId
                }).ToList()
            };
            _db.PublicSectorBudgetVersions.Add(version);
            _audit.Record(companyId, actorId, "PublicSectorBudgetVersion.Created", "PublicSector",
                nameof(PublicSectorBudgetVersion), version.Id, null,
                new { version.FinancialYear, version.Kind, version.VersionNumber, version.Currency,
                    version.AccountingBasis, version.ClassificationBasis, version.EntityScope,
                    version.AuthorityReference, LineCount = version.Lines.Count });
                await _db.SaveChangesAsync(token);
                return version;
            }, ct);
        }

        public async Task MarkBudgetVersionPendingAsync(Guid companyId, Guid versionId, Guid workflowId,
            CancellationToken ct = default)
        {
            var version = await _db.PublicSectorBudgetVersions.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.Id == versionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Budget version not found.");
            if (version.Status != PublicSectorBudgetVersionStatus.Draft)
                throw new InvalidOperationException("Only a draft budget version can be submitted for approval.");
            var total = version.Lines.Sum(x => x.Amount);
            var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x =>
                x.Id == workflowId && x.CompanyId == companyId && x.RequestType == "PublicSectorBudgetVersion" &&
                x.ReferenceId == version.Id && x.Amount == total && x.Status == WorkflowStatus.Pending, ct)
                ?? throw new InvalidOperationException("A matching pending approval workflow is required.");
            version.ApprovalWorkflowId = workflow.Id;
            version.Status = PublicSectorBudgetVersionStatus.PendingApproval;
            await _db.SaveChangesAsync(ct);
        }

        public async Task<PublicSectorBudgetVersion> FinaliseBudgetVersionApprovalAsync(Guid companyId,
            Guid versionId, Guid actorId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                var version = await _db.PublicSectorBudgetVersions.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == versionId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Budget version not found.");
                if (version.Status != PublicSectorBudgetVersionStatus.PendingApproval || !version.ApprovalWorkflowId.HasValue)
                    throw new InvalidOperationException("Only a pending budget version with an approval workflow can be approved.");
                var workflow = await _db.WorkflowRequests.Include(x => x.Approvals).FirstOrDefaultAsync(x =>
                    x.Id == version.ApprovalWorkflowId.Value && x.CompanyId == companyId &&
                    x.RequestType == "PublicSectorBudgetVersion" && x.ReferenceId == version.Id &&
                    x.Status == WorkflowStatus.Approved && x.Approvals.Any(a => a.Approved && a.ApproverId == actorId), token)
                    ?? throw new InvalidOperationException("The independent budget approval workflow has not been approved.");
                if (workflow.SubmittedBy == actorId)
                    throw new InvalidOperationException("The budget submitter cannot finalise their own approval.");
                if (version.Kind == PublicSectorBudgetVersionKind.Revised &&
                    !await _db.PublicSectorBudgetVersions.AnyAsync(x => x.CompanyId == companyId &&
                        x.FinancialYear == version.FinancialYear && x.Kind == PublicSectorBudgetVersionKind.Original &&
                        x.Status == PublicSectorBudgetVersionStatus.Approved, token))
                    throw new InvalidOperationException("The original budget must remain approved before a revised budget can be approved.");
                version.Status = PublicSectorBudgetVersionStatus.Approved;
                version.ApprovedBy = actorId;
                version.ApprovedAt = DateTime.UtcNow;
                _audit.Record(companyId, actorId, "PublicSectorBudgetVersion.Approved", "PublicSector",
                    nameof(PublicSectorBudgetVersion), version.Id,
                    new { Status = PublicSectorBudgetVersionStatus.PendingApproval },
                    new { version.Status, version.ApprovedBy, version.ApprovedAt, version.ApprovalWorkflowId,
                        version.Kind, version.VersionNumber, Total = version.Lines.Sum(x => x.Amount) });
                await _db.SaveChangesAsync(token);
                return version;
            }, ct);
        }

        public Task<PublicSectorBudgetReconciliation> CreateBudgetReconciliationAsync(Guid companyId,
            int financialYear, PublicSectorBudgetReconciliationType type, string description, string statementSection,
            decimal operatingAmount, decimal investingAmount, decimal financingAmount, string supportingReference,
            Guid actorId, CancellationToken ct = default, decimal revenueAmount = 0m, decimal expenseAmount = 0m,
            bool isNoDifferenceAttestation = false, Guid? budgetVersionId = null,
            DateTime? statementPeriodStart = null, DateTime? statementPeriodEnd = null,
            string? statementEntityScope = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateBudgetReconciliationCoreAsync(companyId, financialYear, type, description,
                    statementSection, operatingAmount, investingAmount, financingAmount, supportingReference,
                    actorId, token, revenueAmount, expenseAmount, isNoDifferenceAttestation, budgetVersionId,
                    statementPeriodStart, statementPeriodEnd, statementEntityScope);
            }, ct);
        }

        private async Task<PublicSectorBudgetReconciliation> CreateBudgetReconciliationCoreAsync(Guid companyId,
            int financialYear, PublicSectorBudgetReconciliationType type, string description, string statementSection,
            decimal operatingAmount, decimal investingAmount, decimal financingAmount, string supportingReference,
            Guid actorId, CancellationToken ct = default, decimal revenueAmount = 0m, decimal expenseAmount = 0m,
            bool isNoDifferenceAttestation = false, Guid? budgetVersionId = null,
            DateTime? statementPeriodStart = null, DateTime? statementPeriodEnd = null,
            string? statementEntityScope = null)
        {
            if (financialYear < 2000 || financialYear > 2200 || string.IsNullOrWhiteSpace(description) ||
                string.IsNullOrWhiteSpace(statementSection) || string.IsNullOrWhiteSpace(supportingReference))
                throw new InvalidOperationException("A valid year, description, statement section and supporting reference are required.");
            statementSection = statementSection.Trim();
            if (new[] { "Revenue", "Expense", "Operating", "Investing", "Financing" }
                .Contains(statementSection, StringComparer.OrdinalIgnoreCase))
                statementSection = new[] { "Revenue", "Expense", "Operating", "Investing", "Financing" }
                    .First(x => string.Equals(x, statementSection, StringComparison.OrdinalIgnoreCase));
            var approvedBudget = await _db.PublicSectorBudgetVersions.Where(x =>
                    x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved &&
                    (!budgetVersionId.HasValue || x.Id == budgetVersionId.Value))
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber)
                .FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("The selected approved IPSAS 24 budget version is required before recording a reconciliation.");
            var currentFinalBudget = await _db.PublicSectorBudgetVersions.Where(x =>
                    x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber).FirstAsync(ct);
            if (currentFinalBudget.Id != approvedBudget.Id)
                throw new InvalidOperationException("Reconciliation rows must be tied to the current approved final budget version.");
            var companyName = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                .Select(x => x.Name).SingleAsync(ct);
            var reconciliationPeriodStart = statementPeriodStart ?? approvedBudget.PeriodStart;
            var reconciliationPeriodEnd = statementPeriodEnd ?? approvedBudget.PeriodEnd;
            var reconciliationEntityScope = string.IsNullOrWhiteSpace(statementEntityScope)
                ? companyName : statementEntityScope.Trim();
            if (reconciliationPeriodStart >= reconciliationPeriodEnd)
                throw new InvalidOperationException("The financial-statement reconciliation period must have a valid start and end.");
            if (!string.Equals(reconciliationEntityScope, companyName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only the registered company financial-statement entity is currently available as a source; budget subsets are reconciled against that registered entity.");
            reconciliationEntityScope = companyName;
            if (approvedBudget.AccountingBasis != AccountingBasis.Accrual &&
                approvedBudget.AccountingBasis != AccountingBasis.Cash)
                throw new InvalidOperationException("This budget accounting basis does not yet have an approved IPSAS 24 reconciliation adapter.");
            var allAmountsZero = revenueAmount == 0m && expenseAmount == 0m &&
                operatingAmount == 0m && investingAmount == 0m && financingAmount == 0m;
            if (allAmountsZero != isNoDifferenceAttestation)
                throw new InvalidOperationException("A zero-value reconciliation must be explicitly recorded as a no-difference attestation; a normal reconciliation must contain a signed adjustment.");
            if (!Enum.IsDefined(type))
                throw new InvalidOperationException("A valid IPSAS 24 reconciliation category is required.");
            string? sourceFingerprint = null;
            DateTime? calculatedAt = null;
            if (statementSection is "Revenue" or "Expense")
            {
                var comparison = await GetBudgetComparisonAsync(companyId, financialYear, ct,
                    reconciliationPeriodStart, reconciliationPeriodEnd, reconciliationEntityScope);
                if (!comparison.ComparableActualsAvailable)
                    throw new InvalidOperationException("Reconciliation candidates require complete comparable actuals and current source evidence.");
                var candidate = comparison.AutomaticReconciliationCandidates.SingleOrDefault(x =>
                    x.Type == type && x.StatementSection == statementSection)
                    ?? throw new InvalidOperationException("No automated reconciliation candidate exists for this category and statement section.");
                var expected = candidate.ExpectedAdjustment;
                var amountsMatch = statementSection == "Revenue"
                    ? revenueAmount == expected && expenseAmount == 0m &&
                        operatingAmount == 0m && investingAmount == 0m && financingAmount == 0m
                    : expenseAmount == expected && revenueAmount == 0m &&
                        operatingAmount == 0m && investingAmount == 0m && financingAmount == 0m;
                if (isNoDifferenceAttestation ? expected != 0m : !amountsMatch)
                    throw new InvalidOperationException($"The proposed {type}/{statementSection} reconciliation does not match the system-calculated adjustment of {expected}.");
                sourceFingerprint = candidate.SourceFingerprint;
                calculatedAt = candidate.CalculatedAt;
            }
            if (isNoDifferenceAttestation &&
                !new[] { "Revenue", "Expense" }.Contains(statementSection.Trim(), StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("A no-difference attestation must explicitly cover Revenue or Expense.");
            if (string.Equals(statementSection.Trim(), "Revenue", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(statementSection.Trim(), "Expense", StringComparison.OrdinalIgnoreCase))
            {
                var existingSectionRows = await _db.PublicSectorBudgetReconciliations.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == approvedBudget.Id &&
                    x.StatementPeriodStart == reconciliationPeriodStart &&
                    x.StatementPeriodEnd == reconciliationPeriodEnd &&
                    x.StatementEntityScope == reconciliationEntityScope &&
                    x.Type == type && x.StatementSection == statementSection.Trim() &&
                    x.Status != PublicSectorBudgetReconciliationStatus.Rejected).ToListAsync(ct);
                if (existingSectionRows.Any(x => x.SourceFingerprint == sourceFingerprint))
                    throw new InvalidOperationException("A reconciliation for this category and section already exists for the current source fingerprint. Use its existing approval workflow.");
            }
            // Cash-budget actuals are on the budget's cash basis. Revenue/expense adjustments
            // reconcile those comparable amounts to accrual financial-statement actuals;
            // operating/investing/financing adjustments remain available for the separate cash-flow bridge.
            var reconciliation = new PublicSectorBudgetReconciliation
            {
                CompanyId = companyId, FinancialYear = financialYear, BudgetVersionId = approvedBudget.Id,
                StatementPeriodStart = reconciliationPeriodStart, StatementPeriodEnd = reconciliationPeriodEnd,
                StatementEntityScope = reconciliationEntityScope, SourceFingerprint = sourceFingerprint,
                CalculatedAt = calculatedAt, Type = type,
                Description = description.Trim(), StatementSection = statementSection.Trim(),
                RevenueAmount = revenueAmount, ExpenseAmount = expenseAmount,
                OperatingAmount = operatingAmount, InvestingAmount = investingAmount,
                FinancingAmount = financingAmount, SupportingReference = supportingReference.Trim(),
                IsNoDifferenceAttestation = isNoDifferenceAttestation,
                Status = PublicSectorBudgetReconciliationStatus.Draft, CreatedBy = actorId
            };
            _db.PublicSectorBudgetReconciliations.Add(reconciliation);
            _audit.Record(companyId, actorId, "PublicSectorBudgetReconciliation.Created", "PublicSector",
                nameof(PublicSectorBudgetReconciliation), reconciliation.Id, null,
                new { reconciliation.FinancialYear, reconciliation.Type, reconciliation.Description,
                    reconciliation.StatementSection, reconciliation.RevenueAmount,
                    reconciliation.ExpenseAmount, reconciliation.OperatingAmount,
                    reconciliation.InvestingAmount, reconciliation.FinancingAmount,
                    reconciliation.SupportingReference, reconciliation.IsNoDifferenceAttestation });
            await _db.SaveChangesAsync(ct);
            return reconciliation;
        }

        public async Task<PublicSectorBudgetReconciliation> CreateAutomaticBudgetReconciliationAsync(
            Guid companyId, int financialYear, Guid budgetVersionId, PublicSectorBudgetReconciliationType type,
            string statementSection, string description, string supportingReference,
            DateTime statementPeriodStart, DateTime statementPeriodEnd, string statementEntityScope,
            Guid actorId, CancellationToken ct = default)
        {
            var normalizedSection = statementSection?.Trim();
            if (!Enum.IsDefined(type) ||
                !new[] { "Revenue", "Expense" }.Contains(normalizedSection, StringComparer.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(supportingReference))
                throw new InvalidOperationException("Automatic reconciliation requires a supported reconciliation type, Revenue or Expense section, description and supporting reference.");

            var section = new[] { "Revenue", "Expense" }.Single(x =>
                string.Equals(x, normalizedSection!, StringComparison.OrdinalIgnoreCase));
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"ipsas24-auto-reconciliation:{companyId:N}:{budgetVersionId:N}:{statementPeriodStart:yyyyMMdd}:{statementPeriodEnd:yyyyMMdd}:{type}:{section}",
                    token);
                var report = await GetBudgetComparisonAsync(companyId, financialYear, token,
                    statementPeriodStart, statementPeriodEnd, statementEntityScope);
                if (!report.ComparableActualsAvailable)
                    throw new InvalidOperationException("Automatic reconciliation requires a complete comparable budget actual population: " + report.ComparabilityMessage);
                if (report.FinalBudgetVersionId != budgetVersionId)
                    throw new InvalidOperationException("Automatic reconciliation must reference the current approved final budget version.");
                var candidate = report.AutomaticReconciliationCandidates.SingleOrDefault(x =>
                    x.Type == type && string.Equals(x.StatementSection, section, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("No system-calculated reconciliation candidate is available for the selected type and statement section.");
                if (await _db.PublicSectorBudgetReconciliations.AnyAsync(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId &&
                    x.StatementPeriodStart == report.StatementPeriodStart &&
                    x.StatementPeriodEnd == report.StatementPeriodEnd &&
                    x.StatementEntityScope == report.FinancialStatementEntityScope &&
                    x.Type == type && x.StatementSection == section &&
                    x.SourceFingerprint == candidate.SourceFingerprint &&
                    x.Status != PublicSectorBudgetReconciliationStatus.Rejected, token))
                    throw new InvalidOperationException("An active reconciliation already exists for this calculated type, section, budget version and statement scope.");

                var item = new PublicSectorBudgetReconciliation
                {
                    CompanyId = companyId, FinancialYear = financialYear, BudgetVersionId = budgetVersionId,
                    StatementPeriodStart = report.StatementPeriodStart, StatementPeriodEnd = report.StatementPeriodEnd,
                    StatementEntityScope = report.FinancialStatementEntityScope,
                    SourceFingerprint = candidate.SourceFingerprint, CalculatedAt = candidate.CalculatedAt,
                    Type = type, Description = description.Trim(), StatementSection = section,
                    RevenueAmount = section == "Revenue" ? candidate.ExpectedAdjustment : 0m,
                    ExpenseAmount = section == "Expense" ? candidate.ExpectedAdjustment : 0m,
                    SupportingReference = supportingReference.Trim(),
                    IsNoDifferenceAttestation = candidate.ExpectedAdjustment == 0m,
                    Status = PublicSectorBudgetReconciliationStatus.Draft, CreatedBy = actorId
                };
                _db.PublicSectorBudgetReconciliations.Add(item);
                _audit.Record(companyId, actorId, "PublicSectorBudgetReconciliation.AutomaticDraftCreated",
                    "PublicSector", nameof(PublicSectorBudgetReconciliation), item.Id, null,
                    new { item.BudgetVersionId, item.Type, item.StatementSection, item.RevenueAmount,
                        item.ExpenseAmount, item.SourceFingerprint, item.CalculatedAt,
                        ExpectedAdjustment = candidate.ExpectedAdjustment });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
        }

        public async Task<BudgetAutomaticReconciliationCandidate> GetAutomaticCashFlowBudgetReconciliationCandidateAsync(
            Guid companyId, int financialYear, Guid budgetVersionId, string statementSection,
            CancellationToken ct = default)
        {
            var section = new[] { "Operating", "Investing", "Financing" }.FirstOrDefault(x =>
                string.Equals(x, statementSection?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (section == null)
                throw new InvalidOperationException("Cash-flow reconciliation section must be Operating, Investing or Financing.");
            if (_cashFlow == null)
                throw new InvalidOperationException("The cash-flow statement service is not configured.");

            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId && x.FinancialYear == financialYear &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct)
                ?? throw new InvalidOperationException("An approved cash-basis budget version is required.");
            var currentFinal = await _db.PublicSectorBudgetVersions.Where(x =>
                    x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber)
                .FirstOrDefaultAsync(ct);
            if (currentFinal?.Id != version.Id)
                throw new InvalidOperationException("Cash-flow reconciliation must reference the current approved final cash budget.");

            var companyName = await _db.Companies.IgnoreQueryFilters()
                .Where(x => x.Id == companyId).Select(x => x.Name).SingleAsync(ct);
            var comparison = await GetBudgetComparisonAsync(companyId, financialYear, ct,
                version.PeriodStart, version.PeriodEnd, companyName);
            if (!comparison.ComparableActualsAvailable || comparison.FinalBudgetVersionId != version.Id)
                throw new InvalidOperationException("Cash-flow reconciliation requires complete, current and independently reviewed cash-source populations: " +
                    comparison.ComparabilityMessage);

            var actuals = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == version.Id &&
                x.EffectiveDate >= version.PeriodStart && x.EffectiveDate < version.PeriodEnd &&
                (x.Status == PublicSectorBudgetActualStatus.Certified ||
                 x.Status == PublicSectorBudgetActualStatus.Reversed)).ToListAsync(ct);
            foreach (var actual in actuals)
            {
                if (actual.CashFlowSection is not (CashFlowCategory.Operating or CashFlowCategory.Investing or CashFlowCategory.Financing))
                    throw new InvalidOperationException("Every certified cash actual must be classified as Operating, Investing or Financing before the cash-flow bridge can be prepared.");
                if (!await IsCertifiedCashActualSourceValidAsync(companyId, actual, ct))
                    throw new InvalidOperationException("A certified cash actual is stale or no longer source-valid; reverse and replace it before preparing the cash-flow bridge.");
            }

            var cashFlow = await _cashFlow.GetStatementAsync(companyId, version.PeriodStart,
                version.PeriodEnd.AddTicks(-1), ct);
            if (cashFlow.ReconciliationDifference != 0m)
                throw new InvalidOperationException("The underlying Statement of Cash Flows must reconcile opening cash plus net movement to closing cash before budget reconciliation.");

            decimal budgetActual = actuals.Where(x => string.Equals(x.CashFlowSection.ToString(), section,
                    StringComparison.Ordinal))
                .Sum(x => x.EventKind == PublicSectorBudgetActualEventKind.CashReceipt ? x.Amount : -x.Amount);
            var statementActual = section switch
            {
                "Operating" => cashFlow.NetCashFromOperating,
                "Investing" => cashFlow.NetCashFromInvesting,
                "Financing" => cashFlow.NetCashFromFinancing,
                _ => throw new InvalidOperationException("Unsupported cash-flow section.")
            };
            var expected = statementActual - budgetActual;
            var expectedSources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == version.Id).OrderBy(x => x.Id).ToListAsync(ct);
            var latestSubmissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == version.Id).ToListAsync(ct))
                .GroupBy(x => x.ExpectedCashSourceId)
                .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First())
                .OrderBy(x => x.ExpectedCashSourceId).ToList();
            var registerAttestation = await _db.PublicSectorExpectedCashSourceRegisterAttestations
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == version.Id)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            var reviewedExclusions = await GetReviewedCashSourceExclusionsAsync(companyId, version.Id, ct);
            var fingerprintMaterial = new StringBuilder()
                .Append(version.Id.ToString("N")).Append('|')
                .Append(version.PeriodStart.ToString("O")).Append('|')
                .Append(version.PeriodEnd.ToString("O")).Append('|')
                .Append(companyName).Append('|').Append(section).Append('|')
                .Append(cashFlow.NetProfit).Append('|')
                .Append(cashFlow.NetCashFromOperating).Append('|')
                .Append(cashFlow.NetCashFromInvesting).Append('|')
                .Append(cashFlow.NetCashFromFinancing).Append('|')
                .Append(cashFlow.CashAtStart).Append('|').Append(cashFlow.CashAtEnd).Append('|')
                .Append(cashFlow.ReconciliationDifference).Append('|')
                .AppendJoin(';', cashFlow.OperatingAdjustments.OrderBy(x => x.Label, StringComparer.Ordinal).Select(x => $"{x.Label}:{x.Amount}")).Append('|')
                .AppendJoin(';', cashFlow.InvestingActivities.OrderBy(x => x.Label, StringComparer.Ordinal).Select(x => $"{x.Label}:{x.Amount}")).Append('|')
                .AppendJoin(';', cashFlow.FinancingActivities.OrderBy(x => x.Label, StringComparer.Ordinal).Select(x => $"{x.Label}:{x.Amount}")).Append('|')
                .AppendJoin(';', expectedSources.Select(x =>
                    $"{x.Id:N}:{x.SourceKind}:{x.SourceCode}:{x.SourceName}:{x.SourceIdentifier}:{x.IsRequired}:{x.EffectiveFrom:O}:{x.EffectiveTo:O}:{x.Status}")).Append('|')
                .AppendJoin(';', latestSubmissions.Select(x =>
                    $"{x.Id:N}:{x.ExpectedCashSourceId:N}:{x.SubmissionRevision}:{x.PeriodStart:O}:{x.PeriodEnd:O}:{x.RecordCount}:{x.ControlTotal}:{x.OpeningBalance}:{x.ClosingBalance}:{x.Currency}:{x.EvidenceReference}:{x.Status}:{x.RecordLevelStatus}:{x.ReviewedBy}:{x.ReviewedAt:O}:{x.RecordLevelReviewedBy}:{x.RecordLevelReviewedAt:O}")).Append('|')
                .Append(registerAttestation == null ? "no-register-attestation" :
                    $"{registerAttestation.Id:N}:{registerAttestation.ExpectedSourceCount}:{registerAttestation.EntityScope}:{registerAttestation.EvidenceReference}:{registerAttestation.Status}:{registerAttestation.CertifiedBy}:{registerAttestation.CertifiedAt:O}").Append('|')
                .AppendJoin(';', reviewedExclusions.OrderBy(x => x.SourceKind).ThenBy(x => x.SourceRecordId)
                    .Select(x => $"{x.SourceKind}:{x.SourceRecordId:N}")).Append('|')
                .AppendJoin(';', actuals.OrderBy(x => x.Id).Select(x =>
                    $"{x.Id:N}:{x.SourceKind}:{x.SourceRecordId:N}:{x.EventKind}:{x.CashFlowSection}:{x.SourceReference}:{x.SourceDate:O}:{x.EffectiveDate:O}:{x.Currency}:{x.SourceAmount}:{x.Amount}:{x.ExchangeRateToBudgetCurrency}:{x.ExchangeRateDate:O}:{x.ExchangeRateSource}:{x.ExchangeRateSourceReference}"))
                .ToString();
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintMaterial)));
            return new BudgetAutomaticReconciliationCandidate(PublicSectorBudgetReconciliationType.Basis,
                section, expected,
                $"Difference between certified cash-budget actuals and the Statement of Cash Flows {section.ToLowerInvariant()} section.",
                fingerprint, DateTime.UtcNow);
        }

        public async Task<PublicSectorBudgetReconciliation> CreateAutomaticCashFlowBudgetReconciliationAsync(
            Guid companyId, int financialYear, Guid budgetVersionId, string statementSection,
            string supportingReference, Guid actorId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(supportingReference))
                throw new InvalidOperationException("A cash-flow reconciliation workpaper or evidence reference is required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var section = new[] { "Operating", "Investing", "Financing" }.FirstOrDefault(x =>
                    string.Equals(x, statementSection?.Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Cash-flow reconciliation section must be Operating, Investing or Financing.");
                await _db.AcquireTransactionLockAsync(
                    $"ipsas24-cashflow-reconciliation:{companyId:N}:{budgetVersionId:N}:{section}", token);
                var candidate = await GetAutomaticCashFlowBudgetReconciliationCandidateAsync(
                    companyId, financialYear, budgetVersionId, section, token);
                var version = await _db.PublicSectorBudgetVersions.SingleAsync(x =>
                    x.Id == budgetVersionId && x.CompanyId == companyId, token);
                var companyName = await _db.Companies.IgnoreQueryFilters()
                    .Where(x => x.Id == companyId).Select(x => x.Name).SingleAsync(token);
                if (await _db.PublicSectorBudgetReconciliations.AnyAsync(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId &&
                    x.StatementPeriodStart == version.PeriodStart && x.StatementPeriodEnd == version.PeriodEnd &&
                    x.StatementEntityScope == companyName && x.Type == candidate.Type &&
                    x.StatementSection == section && x.Status != PublicSectorBudgetReconciliationStatus.Rejected, token))
                    throw new InvalidOperationException("An active cash-flow reconciliation already exists for this budget version, period and section.");

                var item = new PublicSectorBudgetReconciliation
                {
                    CompanyId = companyId, FinancialYear = financialYear, BudgetVersionId = version.Id,
                    StatementPeriodStart = version.PeriodStart, StatementPeriodEnd = version.PeriodEnd,
                    StatementEntityScope = companyName, SourceFingerprint = candidate.SourceFingerprint,
                    CalculatedAt = candidate.CalculatedAt, Type = candidate.Type,
                    Description = candidate.Explanation, StatementSection = section,
                    OperatingAmount = section == "Operating" ? candidate.ExpectedAdjustment : 0m,
                    InvestingAmount = section == "Investing" ? candidate.ExpectedAdjustment : 0m,
                    FinancingAmount = section == "Financing" ? candidate.ExpectedAdjustment : 0m,
                    SupportingReference = supportingReference.Trim(),
                    IsNoDifferenceAttestation = candidate.ExpectedAdjustment == 0m,
                    Status = PublicSectorBudgetReconciliationStatus.Draft, CreatedBy = actorId
                };
                _db.PublicSectorBudgetReconciliations.Add(item);
                _audit.Record(companyId, actorId, "PublicSectorBudgetReconciliation.CashFlowAutomaticDraftCreated",
                    "PublicSector", nameof(PublicSectorBudgetReconciliation), item.Id, null,
                    new { item.BudgetVersionId, item.StatementSection, item.OperatingAmount,
                        item.InvestingAmount, item.FinancingAmount, item.SourceFingerprint,
                        item.CalculatedAt, candidate.ExpectedAdjustment });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
        }

        public async Task MarkBudgetReconciliationPendingAsync(Guid companyId, Guid reconciliationId,
            Guid workflowId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorBudgetReconciliations.FirstOrDefaultAsync(x =>
                x.Id == reconciliationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Budget reconciliation row not found.");
            if (item.Status != PublicSectorBudgetReconciliationStatus.Draft)
                throw new InvalidOperationException("Only a draft reconciliation row can be submitted for approval.");
            var fingerprintRequiredSection = new[] { "Revenue", "Expense", "Operating", "Investing", "Financing" }
                .Any(section => string.Equals(section, item.StatementSection, StringComparison.OrdinalIgnoreCase));
            if (fingerprintRequiredSection &&
                (!item.BudgetVersionId.HasValue || !item.StatementPeriodStart.HasValue ||
                 !item.StatementPeriodEnd.HasValue || string.IsNullOrWhiteSpace(item.StatementEntityScope) ||
                 string.IsNullOrWhiteSpace(item.SourceFingerprint) || !item.CalculatedAt.HasValue))
                throw new InvalidOperationException("IPSAS 24 reconciliations must be scoped and fingerprinted against the approved budget version, reporting period and entity before approval.");
            var approvalAmount = Math.Abs(item.RevenueAmount) + Math.Abs(item.ExpenseAmount) +
                Math.Abs(item.OperatingAmount) + Math.Abs(item.InvestingAmount) + Math.Abs(item.FinancingAmount);
            var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x =>
                x.Id == workflowId && x.CompanyId == companyId && x.RequestType == "PublicSectorBudgetReconciliation" &&
                x.ReferenceId == item.Id && x.Amount == approvalAmount && x.Status == WorkflowStatus.Pending, ct)
                ?? throw new InvalidOperationException("A matching pending reconciliation approval workflow is required.");
            item.ApprovalWorkflowId = workflow.Id;
            item.Status = PublicSectorBudgetReconciliationStatus.PendingApproval;
            await _db.SaveChangesAsync(ct);
        }

        public async Task<PublicSectorBudgetReconciliation> FinaliseBudgetReconciliationApprovalAsync(
            Guid companyId, Guid reconciliationId, Guid actorId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                var item = await _db.PublicSectorBudgetReconciliations.FirstOrDefaultAsync(x =>
                    x.Id == reconciliationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Budget reconciliation row not found.");
                if (item.Status != PublicSectorBudgetReconciliationStatus.PendingApproval || !item.ApprovalWorkflowId.HasValue)
                    throw new InvalidOperationException("Only a pending reconciliation row with an approval workflow can be approved.");
                var workflow = await _db.WorkflowRequests.Include(x => x.Approvals).FirstOrDefaultAsync(x =>
                    x.Id == item.ApprovalWorkflowId.Value && x.CompanyId == companyId &&
                    x.RequestType == "PublicSectorBudgetReconciliation" && x.ReferenceId == item.Id &&
                    x.Status == WorkflowStatus.Approved && x.Approvals.Any(a => a.Approved && a.ApproverId == actorId), token)
                    ?? throw new InvalidOperationException("The independent reconciliation approval workflow has not been approved.");
                if (workflow.SubmittedBy == actorId)
                    throw new InvalidOperationException("The reconciliation preparer cannot approve their own reconciliation.");
                if (item.StatementSection is "Revenue" or "Expense")
                {
                    if (!item.BudgetVersionId.HasValue || !item.StatementPeriodStart.HasValue ||
                        !item.StatementPeriodEnd.HasValue || string.IsNullOrWhiteSpace(item.StatementEntityScope))
                        throw new InvalidOperationException("The reconciliation lacks its budget/statement scope.");
                    var comparison = await GetBudgetComparisonAsync(companyId, item.FinancialYear, token,
                        item.StatementPeriodStart, item.StatementPeriodEnd, item.StatementEntityScope);
                    var candidate = comparison.AutomaticReconciliationCandidates.SingleOrDefault(x =>
                        x.Type == item.Type && x.StatementSection == item.StatementSection);
                    if (!comparison.ComparableActualsAvailable || comparison.FinalBudgetVersionId != item.BudgetVersionId ||
                        candidate == null || candidate.SourceFingerprint != item.SourceFingerprint ||
                        (item.IsNoDifferenceAttestation
                            ? candidate.ExpectedAdjustment != 0m
                            : item.StatementSection == "Revenue"
                                ? item.RevenueAmount != candidate.ExpectedAdjustment || item.ExpenseAmount != 0m
                                : item.ExpenseAmount != candidate.ExpectedAdjustment || item.RevenueAmount != 0m))
                        throw new InvalidOperationException("The source data or calculated reconciliation has changed since preparation. Reject and recreate the reconciliation using the current candidate.");
                }
                else if (new[] { "Operating", "Investing", "Financing" }.Any(section =>
                    string.Equals(section, item.StatementSection, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!item.BudgetVersionId.HasValue || !item.StatementPeriodStart.HasValue ||
                        !item.StatementPeriodEnd.HasValue || string.IsNullOrWhiteSpace(item.StatementEntityScope))
                        throw new InvalidOperationException("The cash-flow reconciliation lacks its approved budget and reporting scope.");
                    var candidate = await GetAutomaticCashFlowBudgetReconciliationCandidateAsync(
                        companyId, item.FinancialYear, item.BudgetVersionId.Value, item.StatementSection, token);
                    var amountMatches = candidate.StatementSection switch
                    {
                        "Operating" => item.OperatingAmount == candidate.ExpectedAdjustment &&
                            item.InvestingAmount == 0m && item.FinancingAmount == 0m,
                        "Investing" => item.InvestingAmount == candidate.ExpectedAdjustment &&
                            item.OperatingAmount == 0m && item.FinancingAmount == 0m,
                        "Financing" => item.FinancingAmount == candidate.ExpectedAdjustment &&
                            item.OperatingAmount == 0m && item.InvestingAmount == 0m,
                        _ => false
                    };
                    if (!string.Equals(item.SourceFingerprint, candidate.SourceFingerprint, StringComparison.Ordinal) ||
                        item.Type != candidate.Type ||
                        (item.IsNoDifferenceAttestation ? candidate.ExpectedAdjustment != 0m : !amountMatches))
                        throw new InvalidOperationException("The cash-flow source data or calculated adjustment has changed since preparation. Reject and recreate the reconciliation using the current candidate.");
                }
                item.Status = PublicSectorBudgetReconciliationStatus.Approved;
                item.ApprovedBy = actorId;
                item.ApprovedAt = DateTime.UtcNow;
                _audit.Record(companyId, actorId, "PublicSectorBudgetReconciliation.Approved", "PublicSector",
                    nameof(PublicSectorBudgetReconciliation), item.Id,
                    new { Status = PublicSectorBudgetReconciliationStatus.PendingApproval },
                    new { item.Status, item.ApprovedBy, item.ApprovedAt, item.ApprovalWorkflowId,
                        item.Type, item.OperatingAmount, item.InvestingAmount, item.FinancingAmount });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
        }

        private async Task<(int Bank, int Ar, int Ap)> GetCashPeriodSourceCountsAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            var bank = await _db.BankTransactions.CountAsync(x => x.CompanyId == companyId &&
                x.TransactionDate >= periodStart && x.TransactionDate < periodEnd, ct);
            var ar = await _db.ArReceipts.CountAsync(x => x.CompanyId == companyId &&
                x.ReceiptDate >= periodStart && x.ReceiptDate < periodEnd, ct);
            var ap = await _db.ApPayments.CountAsync(x => x.CompanyId == companyId &&
                x.PaymentDate >= periodStart && x.PaymentDate < periodEnd, ct);
            return (bank, ar, ap);
        }

        public async Task<bool> HasValidCertifiedZeroActivityAttestationAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct);
            if (version == null) return false;

            var attestation = await _db.PublicSectorCashPeriodAttestations.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.BudgetVersionId == version.Id &&
                x.PeriodStart == version.PeriodStart && x.PeriodEnd == version.PeriodEnd &&
                x.Status == "Certified" && x.CertifiedBy != null && x.CertifiedAt != null, ct);
            if (attestation == null || attestation.ObservedBankTransactionCount != 0 ||
                attestation.ObservedArReceiptCount != 0 || attestation.ObservedApPaymentCount != 0)
                return false;

            var counts = await GetCashPeriodSourceCountsAsync(companyId, version.PeriodStart, version.PeriodEnd, ct);
            return counts.Bank == 0 && counts.Ar == 0 && counts.Ap == 0;
        }

        public async Task<PublicSectorCashPeriodAttestation> CreateCashPeriodAttestationAsync(
            Guid companyId, Guid budgetVersionId, string evidenceReference, Guid actorId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(evidenceReference))
                throw new InvalidOperationException("A supporting evidence reference is required for a zero-activity declaration.");
            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct)
                ?? throw new InvalidOperationException("An approved cash-basis budget version is required.");
            var latestApprovedVersionId = await _db.PublicSectorBudgetVersions.Where(x =>
                    x.CompanyId == companyId && x.FinancialYear == version.FinancialYear &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved && x.AccountingBasis == AccountingBasis.Cash)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber)
                .Select(x => x.Id).FirstAsync(ct);
            if (latestApprovedVersionId != version.Id)
                throw new InvalidOperationException("The zero-activity attestation must reference the latest approved cash budget version.");
            var counts = await GetCashPeriodSourceCountsAsync(companyId, version.PeriodStart, version.PeriodEnd, ct);
            if (counts.Bank + counts.Ar + counts.Ap != 0)
                throw new InvalidOperationException($"Zero-activity attestation is not permitted: source records exist (bank {counts.Bank}, AR receipts {counts.Ar}, AP payments {counts.Ap}). Capture and certify the actual source events instead.");
            if (await _db.PublicSectorCashPeriodAttestations.AnyAsync(x =>
                x.CompanyId == companyId && x.BudgetVersionId == version.Id &&
                x.PeriodStart == version.PeriodStart && x.PeriodEnd == version.PeriodEnd, ct))
                throw new InvalidOperationException("A period attestation already exists for this approved budget version.");
            var item = new PublicSectorCashPeriodAttestation
            {
                CompanyId = companyId, BudgetVersionId = version.Id,
                PeriodStart = version.PeriodStart, PeriodEnd = version.PeriodEnd,
                ObservedBankTransactionCount = counts.Bank, ObservedArReceiptCount = counts.Ar,
                ObservedApPaymentCount = counts.Ap, EvidenceReference = evidenceReference.Trim(),
                Status = "Draft", CreatedBy = actorId
            };
            _db.PublicSectorCashPeriodAttestations.Add(item);
            _audit.Record(companyId, actorId, "PublicSectorCashPeriodAttestation.Created", "PublicSector",
                nameof(PublicSectorCashPeriodAttestation), item.Id, null,
                new { item.BudgetVersionId, item.PeriodStart, item.PeriodEnd, counts.Bank, counts.Ar, counts.Ap, item.EvidenceReference });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorCashPeriodAttestation> SubmitCashPeriodAttestationAsync(
            Guid companyId, Guid attestationId, Guid actorId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorCashPeriodAttestations.FirstOrDefaultAsync(x =>
                x.Id == attestationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash period attestation not found.");
            if (item.Status != "Draft" || item.CreatedBy != actorId)
                throw new InvalidOperationException("Only the preparer may submit a draft cash period attestation.");
            var counts = await GetCashPeriodSourceCountsAsync(companyId, item.PeriodStart, item.PeriodEnd, ct);
            if (counts.Bank + counts.Ar + counts.Ap != 0)
                throw new InvalidOperationException("Source activity has appeared since preparation; the zero-activity attestation cannot be submitted.");
            item.ObservedBankTransactionCount = counts.Bank;
            item.ObservedArReceiptCount = counts.Ar;
            item.ObservedApPaymentCount = counts.Ap;
            item.SubmittedBy = actorId;
            item.SubmittedAt = DateTime.UtcNow;
            item.Status = "PendingCertification";
            _audit.Record(companyId, actorId, "PublicSectorCashPeriodAttestation.Submitted", "PublicSector",
                nameof(PublicSectorCashPeriodAttestation), item.Id, new { Status = "Draft" },
                new { item.Status, item.SubmittedBy, item.SubmittedAt });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorCashPeriodAttestation> CertifyCashPeriodAttestationAsync(
            Guid companyId, Guid attestationId, Guid certifierId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorCashPeriodAttestations.FirstOrDefaultAsync(x =>
                x.Id == attestationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash period attestation not found.");
            if (item.Status != "PendingCertification")
                throw new InvalidOperationException("Only a pending cash period attestation can be certified.");
            if (item.CreatedBy == certifierId || item.SubmittedBy == certifierId)
                throw new InvalidOperationException("The preparer or submitter cannot certify their own zero-activity attestation.");
            var counts = await GetCashPeriodSourceCountsAsync(companyId, item.PeriodStart, item.PeriodEnd, ct);
            if (counts.Bank + counts.Ar + counts.Ap != 0)
            {
                item.Status = "Rejected";
                item.RejectionReason = $"Source activity detected before certification (bank {counts.Bank}, AR receipts {counts.Ar}, AP payments {counts.Ap}).";
                await _db.SaveChangesAsync(ct);
                throw new InvalidOperationException("Zero-activity certification rejected because source records now exist. Capture and certify the actual transactions.");
            }
            if (item.ObservedBankTransactionCount != 0 || item.ObservedArReceiptCount != 0 ||
                item.ObservedApPaymentCount != 0)
                throw new InvalidOperationException("The recorded source-count evidence is inconsistent with a zero-activity declaration.");
            item.Status = "Certified";
            item.CertifiedBy = certifierId;
            item.CertifiedAt = DateTime.UtcNow;
            _audit.Record(companyId, certifierId, "PublicSectorCashPeriodAttestation.Certified", "PublicSector",
                nameof(PublicSectorCashPeriodAttestation), item.Id,
                new { Status = "PendingCertification" },
                new { item.Status, item.CertifiedBy, item.CertifiedAt, item.ObservedBankTransactionCount,
                    item.ObservedArReceiptCount, item.ObservedApPaymentCount, item.EvidenceReference });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        private static readonly HashSet<string> ExpectedCashSourceKinds = new(StringComparer.OrdinalIgnoreCase)
        {
            "BankAccount", "ReceivablesControl", "PayablesControl", "ExternalCashbook"
        };

        private sealed record ExpectedCashSourceRecord(
            decimal Amount, string Reference, DateTime EffectiveDate, string Currency,
            Guid? JournalEntryId, bool IsReconciled, bool IsExternalStatementExclusion = false,
            Guid? ReversalActualId = null);

        private sealed record ExpectedCashSourcePopulation(
            HashSet<Guid> RecordIds, Dictionary<Guid, ExpectedCashSourceRecord> Records,
            decimal ControlTotal, bool CurrencyMatches, decimal? NetMovement,
            decimal? OpeningGlBalance, decimal? ClosingGlBalance);

        private async Task<decimal> GetControlGlBalanceAsync(
            Guid companyId, Guid controlAccountId, string currency, DateTime asOf,
            bool liability, CancellationToken ct)
        {
            return await _db.JournalLines.Where(line =>
                line.GlAccountId == controlAccountId && line.Currency == currency &&
                line.JournalEntry!.CompanyId == companyId && line.JournalEntry.EntryDate < asOf &&
                (line.JournalEntry.Status == JournalStatus.Posted ||
                    line.JournalEntry.Status == JournalStatus.Reversed))
                .SumAsync(line => liability ? line.Credit - line.Debit : line.Debit - line.Credit, ct);
        }

        private static bool CloseEnough(decimal left, decimal right) =>
            Math.Abs(left - right) <= 0.000001m;

        private static bool AreCashSourceSubmissionBalancesReconciled(
            PublicSectorExpectedCashSource expected, decimal openingBalance, decimal closingBalance,
            ExpectedCashSourcePopulation population)
        {
            if (expected.SourceKind == "ExternalCashbook")
                return population.OpeningGlBalance.HasValue && population.ClosingGlBalance.HasValue &&
                    openingBalance == population.OpeningGlBalance.Value &&
                    closingBalance == population.ClosingGlBalance.Value;
            return population.OpeningGlBalance.HasValue && population.ClosingGlBalance.HasValue &&
                CloseEnough(openingBalance, population.OpeningGlBalance.Value) &&
                CloseEnough(closingBalance, population.ClosingGlBalance.Value);
        }

        private static bool HasValidExternalCashbookDisposition(ExternalCashbookImportedTransaction row)
        {
            var hasNoMatch = !row.MatchedBankTransactionId.HasValue &&
                !row.MatchedArReceiptId.HasValue && !row.MatchedApPaymentId.HasValue;
            var hasNoMatchActor = !row.MatchedBy.HasValue && !row.MatchedAt.HasValue;
            var hasNoExclusion = !row.ExcludedBy.HasValue && !row.ExcludedAt.HasValue &&
                string.IsNullOrWhiteSpace(row.ExclusionReason);
            return row.Status switch
            {
                ExternalCashbookTransactionStatus.Imported =>
                    hasNoMatch && hasNoMatchActor && hasNoExclusion,
                ExternalCashbookTransactionStatus.MatchedToBank =>
                    row.MatchedBankTransactionId.HasValue && !row.MatchedArReceiptId.HasValue &&
                    !row.MatchedApPaymentId.HasValue && row.MatchedBy.HasValue && row.MatchedAt.HasValue &&
                    hasNoExclusion,
                ExternalCashbookTransactionStatus.MatchedToArReceipt =>
                    !row.MatchedBankTransactionId.HasValue && row.MatchedArReceiptId.HasValue &&
                    !row.MatchedApPaymentId.HasValue && row.MatchedBy.HasValue && row.MatchedAt.HasValue &&
                    hasNoExclusion,
                ExternalCashbookTransactionStatus.MatchedToApPayment =>
                    !row.MatchedBankTransactionId.HasValue && !row.MatchedArReceiptId.HasValue &&
                    row.MatchedApPaymentId.HasValue && row.MatchedBy.HasValue && row.MatchedAt.HasValue &&
                    hasNoExclusion,
                ExternalCashbookTransactionStatus.Excluded =>
                    hasNoMatch && hasNoMatchActor && row.ExcludedBy.HasValue &&
                    row.ExcludedAt.HasValue && !string.IsNullOrWhiteSpace(row.ExclusionReason),
                _ => false
            };
        }

        private async Task<List<ExternalCashbookImportedTransaction>> GetValidatedExternalCashbookBatchRowsAsync(
            Guid companyId, ExternalCashbookImportBatch batch, CancellationToken ct)
        {
            if (batch.CompanyId != companyId || batch.Status != ExternalCashbookImportStatus.Authenticated ||
                !batch.ReviewWorkflowId.HasValue ||
                !batch.IndependentlyReviewedBy.HasValue || !batch.IndependentlyReviewedAt.HasValue ||
                string.IsNullOrWhiteSpace(batch.IndependentEvidenceReference) ||
                batch.UploadedBy == batch.IndependentlyReviewedBy)
                throw new InvalidOperationException("An independently authenticated external cashbook batch is required.");
            var approvedReview = await _db.WorkflowRequests.AnyAsync(x =>
                x.Id == batch.ReviewWorkflowId.Value && x.CompanyId == companyId &&
                x.RequestType == "ExternalCashbookImportBatch" && x.ReferenceId == batch.Id &&
                x.SubmittedBy == batch.UploadedBy && x.Status == WorkflowStatus.Approved &&
                x.Approvals.Any(a => a.CompanyId == companyId && a.Approved &&
                    a.ApproverId == batch.IndependentlyReviewedBy.Value), ct);
            if (!approvedReview)
                throw new InvalidOperationException("The external cashbook batch lacks its approved, independent workflow decision.");
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(batch.OriginalBytes)).ToLowerInvariant();
            if (batch.ByteLength != batch.OriginalBytes.LongLength || !string.Equals(digest, batch.Sha256, StringComparison.Ordinal))
                throw new InvalidOperationException("The external cashbook source bytes failed their retained length or SHA-256 integrity check.");
            var parsed = ExternalCashbookCsvParser.Parse(batch.OriginalBytes, batch.Currency,
                batch.PeriodStart, batch.PeriodEnd, batch.TotalDebits, batch.TotalCredits,
                batch.OpeningBalance, batch.ClosingBalance, batch.TransactionCount, batch.CreditsIncreaseBalance);
            var rows = await _db.ExternalCashbookImportedTransactions.Where(x =>
                x.CompanyId == companyId && x.ImportBatchId == batch.Id).ToListAsync(ct);
            var parsedById = parsed.Transactions.ToDictionary(x => x.ExternalTransactionId, StringComparer.Ordinal);
            if (rows.Count != batch.TransactionCount || rows.Any(row =>
                !parsedById.TryGetValue(row.ExternalTransactionId, out var p) ||
                p.TransactionFingerprint != row.TransactionFingerprint || p.TransactionDate != row.TransactionDate ||
                p.Debit != row.Debit || p.Credit != row.Credit ||
                !string.Equals(p.Currency, row.Currency, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The persisted external cashbook population no longer agrees with its authenticated original file.");
            return rows;
        }

        private async Task<bool> IsExternalCashbookDuplicateMatchValidAsync(
            Guid companyId, ExternalCashbookImportedTransaction row,
            ExternalCashbookImportBatch batch, CancellationToken ct)
        {
            if (!row.MatchedBy.HasValue || !row.MatchedAt.HasValue ||
                row.MatchedBy == batch.UploadedBy || row.MatchedBy == batch.IndependentlyReviewedBy)
                return false;
            if (row.Status == ExternalCashbookTransactionStatus.MatchedToBank)
            {
                if (!row.MatchedBankTransactionId.HasValue) return false;
                var bank = await _db.BankTransactions.FirstOrDefaultAsync(x =>
                    x.Id == row.MatchedBankTransactionId.Value && x.CompanyId == companyId, ct);
                if (bank == null || !bank.JournalEntryId.HasValue ||
                    !await _db.JournalEntries.AnyAsync(x => x.Id == bank.JournalEntryId.Value &&
                        x.CompanyId == companyId && x.Status == JournalStatus.Posted, ct))
                    return false;
                var accountCurrency = await _db.BankAccounts.Where(x =>
                    x.Id == bank.BankAccountId && x.CompanyId == companyId).Select(x => x.Currency).SingleOrDefaultAsync(ct);
                var reference = string.IsNullOrWhiteSpace(bank.Reference) ? string.Empty : bank.Reference.Trim();
                return bank.TransactionDate == row.TransactionDate && bank.Debit == row.Debit &&
                    bank.Credit == row.Credit && string.Equals(accountCurrency, row.Currency, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(reference, row.SourceDocumentReference.Trim(), StringComparison.Ordinal);
            }
            if (row.Status == ExternalCashbookTransactionStatus.MatchedToArReceipt)
            {
                if (!row.MatchedArReceiptId.HasValue) return false;
                var receipt = await _db.ArReceipts.FirstOrDefaultAsync(x =>
                    x.Id == row.MatchedArReceiptId.Value && x.CompanyId == companyId, ct);
                var inflow = batch.CreditsIncreaseBalance ? row.Credit > 0m : row.Debit > 0m;
                return receipt != null && receipt.JournalEntryId.HasValue && inflow &&
                    await _db.JournalEntries.AnyAsync(x => x.Id == receipt.JournalEntryId.Value &&
                        x.CompanyId == companyId && x.Status == JournalStatus.Posted, ct) &&
                    receipt.ReceiptDate == row.TransactionDate && receipt.Amount == row.Debit + row.Credit &&
                    string.Equals(receipt.Currency, row.Currency, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals((receipt.Reference ?? string.Empty).Trim(),
                        row.SourceDocumentReference.Trim(), StringComparison.Ordinal);
            }
            if (row.Status == ExternalCashbookTransactionStatus.MatchedToApPayment)
            {
                if (!row.MatchedApPaymentId.HasValue) return false;
                var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                    x.Id == row.MatchedApPaymentId.Value && x.CompanyId == companyId, ct);
                var outflow = batch.CreditsIncreaseBalance ? row.Debit > 0m : row.Credit > 0m;
                return payment != null && payment.JournalEntryId.HasValue && outflow &&
                    await _db.JournalEntries.AnyAsync(x => x.Id == payment.JournalEntryId.Value &&
                        x.CompanyId == companyId && x.Status == JournalStatus.Posted, ct) &&
                    payment.PaymentDate == row.TransactionDate && payment.Amount == row.Debit + row.Credit &&
                    string.Equals(payment.Currency, row.Currency, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals((payment.BankReference ?? string.Empty).Trim(),
                        row.SourceDocumentReference.Trim(), StringComparison.Ordinal);
            }
            return false;
        }

        private async Task<(ExternalCashbookImportedTransaction Transaction, ExternalCashbookImportBatch Batch)>
            GetAuthenticatedExternalCashbookActualSourceAsync(Guid companyId, Guid budgetVersionId,
                Guid sourceRecordId, CancellationToken ct)
        {
            var row = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                x.Id == sourceRecordId && x.CompanyId == companyId &&
                x.Status == ExternalCashbookTransactionStatus.Imported, ct)
                ?? throw new InvalidOperationException("An unmatched, non-excluded external cashbook transaction is required.");
            if (!HasValidExternalCashbookDisposition(row))
                throw new InvalidOperationException("The external cashbook transaction has inconsistent match or exclusion disposition metadata.");
            if (await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
                x.CompanyId == companyId && x.Status != ExternalCashbookTransferPairStatus.Rejected &&
                (x.FromTransactionId == row.Id || x.ToTransactionId == row.Id), ct))
                throw new InvalidOperationException("A source row in an approved inter-account transfer pair cannot be recognised as budget revenue or expenditure.");
            var batch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                x.Id == row.ImportBatchId && x.CompanyId == companyId &&
                x.Status == ExternalCashbookImportStatus.Authenticated, ct)
                ?? throw new InvalidOperationException("The external cashbook transaction has no authenticated source batch.");
            var registration = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                x.Id == batch.ExpectedCashSourceId && x.CompanyId == companyId &&
                x.BudgetVersionId == budgetVersionId && x.SourceKind == "ExternalCashbook" && x.Status == "Approved", ct)
                ?? throw new InvalidOperationException("The external cashbook batch is not bound to an approved registration for this budget version.");
            if (registration.SourceOwnerAuthorityReviewStatus != "DocumentaryEvidenceReviewed" ||
                !registration.SourceOwnerAuthorityReviewedBy.HasValue || !registration.SourceOwnerAuthorityReviewedAt.HasValue ||
                batch.SourceSystemCode != registration.ExternalSourceSystemCode ||
                batch.SourceLedgerIdentifier != registration.ExternalLedgerIdentifier ||
                batch.SourceAccountCode != registration.ExternalAccountCode ||
                !string.Equals(batch.Currency, registration.ExternalCurrency, StringComparison.OrdinalIgnoreCase) ||
                batch.CreditsIncreaseBalance != registration.ExternalCreditsIncreaseBalance ||
                batch.PeriodStart < registration.EffectiveFrom || batch.PeriodEnd > registration.EffectiveTo ||
                row.TransactionDate < batch.PeriodStart || row.TransactionDate >= batch.PeriodEnd)
                throw new InvalidOperationException("The external cashbook source identity, authority review or effective period no longer agrees with its approved registration.");
            var rows = await GetValidatedExternalCashbookBatchRowsAsync(companyId, batch, ct);
            if (!rows.Any(x => x.Id == row.Id))
                throw new InvalidOperationException("The transaction is not present in the authenticated source population.");
            return (row, batch);
        }

        // Re-read the live source population rather than trusting a previously submitted count.
        // SourceIdentifier is the internal BankAccount ID or the AR/AP control GL account ID.
        private async Task<ExpectedCashSourcePopulation> GetExpectedCashSourcePopulationAsync(
            Guid companyId, PublicSectorExpectedCashSource expected, DateTime periodStart,
            DateTime periodEnd, string currency, CancellationToken ct)
        {
            if (expected.SourceKind == "ExternalCashbook")
            {
                if (expected.Status != "Approved" || expected.SourceOwnerAuthorityReviewStatus != "DocumentaryEvidenceReviewed" ||
                    !expected.SourceOwnerAuthorityReviewedBy.HasValue || !expected.SourceOwnerAuthorityReviewedAt.HasValue ||
                    string.IsNullOrWhiteSpace(expected.ExternalSourceSystemCode) ||
                    string.IsNullOrWhiteSpace(expected.ExternalLedgerIdentifier) ||
                    string.IsNullOrWhiteSpace(expected.ExternalAccountCode) ||
                    string.IsNullOrWhiteSpace(expected.ExternalCurrency) || !expected.ExternalCreditsIncreaseBalance.HasValue)
                    throw new InvalidOperationException($"External cashbook source {expected.SourceCode} has no complete, independently reviewed registration.");
                var batches = await _db.ExternalCashbookImportBatches.Where(x =>
                    x.CompanyId == companyId && x.ExpectedCashSourceId == expected.Id &&
                    x.Status != ExternalCashbookImportStatus.Rejected &&
                    x.PeriodStart >= periodStart && x.PeriodEnd <= periodEnd)
                    .OrderBy(x => x.PeriodStart).ThenBy(x => x.PeriodEnd).ToListAsync(ct);
                if (batches.Count == 0)
                    throw new InvalidOperationException($"External cashbook source {expected.SourceCode} has no authenticated imports covering the reporting period.");
                var records = new Dictionary<Guid, ExpectedCashSourceRecord>();
                var coveredUntil = periodStart;
                decimal controlTotal = 0m, netMovement = 0m;
                decimal? openingBalance = null, closingBalance = null;
                foreach (var batch in batches)
                {
                    if (batch.PeriodStart != coveredUntil || batch.PeriodEnd <= batch.PeriodStart ||
                        batch.SourceSystemCode != expected.ExternalSourceSystemCode ||
                        batch.SourceLedgerIdentifier != expected.ExternalLedgerIdentifier ||
                        batch.SourceAccountCode != expected.ExternalAccountCode ||
                        !string.Equals(batch.Currency, expected.ExternalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(batch.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                        batch.CreditsIncreaseBalance != expected.ExternalCreditsIncreaseBalance ||
                        batch.PeriodStart < expected.EffectiveFrom || batch.PeriodEnd > expected.EffectiveTo)
                        throw new InvalidOperationException($"External cashbook source {expected.SourceCode} has a source-identity, currency, sign-convention or period-continuity mismatch.");
                    var rows = await GetValidatedExternalCashbookBatchRowsAsync(companyId, batch, ct);
                    if (rows.Sum(x => x.Debit) != batch.TotalDebits || rows.Sum(x => x.Credit) != batch.TotalCredits)
                        throw new InvalidOperationException($"External cashbook source {expected.SourceCode} row totals no longer agree with batch controls.");
                    var batchRowIds = rows.Select(x => x.Id).ToArray();
                    if (await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
                        x.CompanyId == companyId && x.Status == ExternalCashbookTransferPairStatus.PendingApproval &&
                        (batchRowIds.Contains(x.FromTransactionId) || batchRowIds.Contains(x.ToTransactionId)), ct))
                        throw new InvalidOperationException("A cashbook source row has a pending transfer-pair proposal. Resolve that independent approval before source-population certification.");
                    var approvedTransferPairs = await _db.ExternalCashbookTransferPairs.Where(x =>
                        x.CompanyId == companyId && x.Status == ExternalCashbookTransferPairStatus.Approved &&
                        (batchRowIds.Contains(x.FromTransactionId) || batchRowIds.Contains(x.ToTransactionId)))
                        .ToListAsync(ct);
                    var approvedTransferRowIds = approvedTransferPairs
                        .SelectMany(x => new[] { x.FromTransactionId, x.ToTransactionId }).ToHashSet();
                    foreach (var row in rows)
                    {
                        var amount = Math.Max(row.Debit, row.Credit);
                        if (amount <= 0m || row.Debit < 0m || row.Credit < 0m ||
                            (row.Debit > 0m && row.Credit > 0m) ||
                            row.TransactionDate < periodStart || row.TransactionDate >= periodEnd ||
                            !string.Equals(row.Currency, currency, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"External cashbook source {expected.SourceCode} contains an invalid or out-of-period transaction.");
                        if (!HasValidExternalCashbookDisposition(row))
                            throw new InvalidOperationException($"External cashbook transaction {row.ExternalTransactionId} has inconsistent match or exclusion disposition metadata.");
                        Guid? linkedReversalActualId = null;
                        if (row.IsReversal)
                        {
                            linkedReversalActualId = await _db.PublicSectorBudgetExecutionActuals
                                .Where(x => x.CompanyId == companyId &&
                                    x.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                                    x.ReversalSourceRecordId == row.Id &&
                                    x.ReversalOfId.HasValue &&
                                    x.Status == PublicSectorBudgetActualStatus.Certified)
                                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
                            if (row.Status == ExternalCashbookTransactionStatus.Imported && !linkedReversalActualId.HasValue)
                                throw new InvalidOperationException($"External cashbook reversal {row.ExternalTransactionId} must be linked to a certified compensating actual or independently excluded.");
                            if (row.Status == ExternalCashbookTransactionStatus.Excluded && linkedReversalActualId.HasValue)
                                throw new InvalidOperationException($"External cashbook reversal {row.ExternalTransactionId} cannot be both independently excluded and recognised through a compensating actual.");
                            if (row.Status != ExternalCashbookTransactionStatus.Imported &&
                                row.Status != ExternalCashbookTransactionStatus.Excluded)
                                throw new InvalidOperationException($"External cashbook reversal {row.ExternalTransactionId} must be independently excluded or linked to a certified compensating actual.");
                        }
                        var duplicateEvidence = row.Status != ExternalCashbookTransactionStatus.Imported || approvedTransferRowIds.Contains(row.Id);
                        if (row.Status == ExternalCashbookTransactionStatus.Excluded &&
                            (row.ExcludedBy == batch.UploadedBy || row.ExcludedBy == batch.IndependentlyReviewedBy))
                            throw new InvalidOperationException($"External cashbook transaction {row.ExternalTransactionId} was excluded by the uploader or source authenticator.");
                        if (row.Status is ExternalCashbookTransactionStatus.MatchedToBank or
                            ExternalCashbookTransactionStatus.MatchedToArReceipt or
                            ExternalCashbookTransactionStatus.MatchedToApPayment)
                        {
                            if (row.MatchedBy == batch.UploadedBy || row.MatchedBy == batch.IndependentlyReviewedBy ||
                                !await IsExternalCashbookDuplicateMatchValidAsync(companyId, row, batch, ct))
                                throw new InvalidOperationException($"External cashbook transaction {row.ExternalTransactionId} has a stale, invalid or non-independent cross-source match.");
                        }
                        var reference = string.IsNullOrWhiteSpace(row.SourceDocumentReference) ? row.ExternalTransactionId : row.SourceDocumentReference;
                        if (!records.TryAdd(row.Id, new ExpectedCashSourceRecord(amount, reference,
                            row.TransactionDate, row.Currency, null, true, duplicateEvidence, linkedReversalActualId)))
                            throw new InvalidOperationException("An external cashbook transaction is duplicated in the live source population.");
                        controlTotal += amount;
                    }
                    var movement = batch.CreditsIncreaseBalance
                        ? batch.TotalCredits - batch.TotalDebits : batch.TotalDebits - batch.TotalCredits;
                    if (batch.OpeningBalance + movement != batch.ClosingBalance)
                        throw new InvalidOperationException($"External cashbook source {expected.SourceCode} batch balances do not reconcile.");
                    openingBalance ??= batch.OpeningBalance;
                    if (closingBalance.HasValue && closingBalance.Value != batch.OpeningBalance)
                        throw new InvalidOperationException($"External cashbook source {expected.SourceCode} consecutive balances do not agree.");
                    closingBalance = batch.ClosingBalance;
                    netMovement += movement;
                    coveredUntil = batch.PeriodEnd;
                }
                if (coveredUntil != periodEnd)
                    throw new InvalidOperationException($"External cashbook source {expected.SourceCode} does not cover the complete reporting period without gaps.");
                return new ExpectedCashSourcePopulation(records.Keys.ToHashSet(), records, controlTotal,
                    records.Values.All(x => string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase)),
                    netMovement, openingBalance, closingBalance);
            }

            if (!Guid.TryParse(expected.SourceIdentifier, out var sourceId))
                throw new InvalidOperationException($"Expected source {expected.SourceCode} has no valid internal source identifier.");

            if (expected.SourceKind == "BankAccount")
            {
                var account = await _db.BankAccounts.FirstOrDefaultAsync(x =>
                    x.Id == sourceId && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException($"Registered bank account {expected.SourceCode} no longer exists in this company.");
                var rows = await _db.BankTransactions.Where(x =>
                    x.CompanyId == companyId && x.BankAccountId == sourceId &&
                    x.TransactionDate >= periodStart && x.TransactionDate < periodEnd)
                    .Select(x => new { x.Id, x.Debit, x.Credit, x.Reference, x.TransactionDate,
                        x.JournalEntryId, x.IsReconciled, x.MatchedStatementLineHash })
                    .ToListAsync(ct);
                if (rows.Any(x => x.Debit < 0m || x.Credit < 0m ||
                    (x.Debit > 0m && x.Credit > 0m) || Math.Max(x.Debit, x.Credit) <= 0m))
                    throw new InvalidOperationException($"Bank source {expected.SourceCode} contains a transaction with invalid debit/credit amounts.");

                var statementBatches = await _db.BankStatementImportBatches.Where(x =>
                    x.CompanyId == companyId && x.BankAccountId == sourceId &&
                    x.PeriodStart >= periodStart && x.PeriodEnd <= periodEnd)
                    .OrderBy(x => x.PeriodStart)
                    .Select(x => new
                    {
                        x.Id, x.PeriodStart, x.PeriodEnd, x.Status, x.AuthenticationMethod,
                        x.AuthenticatedBy, x.AuthenticatedAt, x.CompletenessCertifiedBy,
                        x.CompletenessCertifiedAt, x.UploadedBy, x.ByteLength, x.Sha256,
                        x.OriginalBytes, x.OpeningBalance, x.ClosingBalance, x.TotalDebits, x.TotalCredits,
                        x.TransactionCount
                    }).ToListAsync(ct);
                if (statementBatches.Count == 0)
                        throw new InvalidOperationException($"Bank source {expected.SourceCode} requires authenticated external statement evidence for the reporting period.");
                var coveredUntil = periodStart;
                decimal statementDebits = 0m, statementCredits = 0m;
                foreach (var batch in statementBatches)
                    {
                        if (batch.PeriodStart != coveredUntil || batch.PeriodEnd <= batch.PeriodStart ||
                            batch.Status != BankStatementImportStatus.Certified ||
                            batch.AuthenticationMethod != BankStatementOriginAuthenticationMethod.IndependentBankConfirmation ||
                            !batch.AuthenticatedBy.HasValue || !batch.AuthenticatedAt.HasValue ||
                            !batch.CompletenessCertifiedBy.HasValue || !batch.CompletenessCertifiedAt.HasValue ||
                            batch.UploadedBy == batch.AuthenticatedBy ||
                            batch.UploadedBy == batch.CompletenessCertifiedBy ||
                            batch.AuthenticatedBy == batch.CompletenessCertifiedBy ||
                            !BankStatementEvidenceValidator.ValidateStoredBytes(
                                batch.OriginalBytes, batch.Sha256, batch.ByteLength).IsValid ||
                            batch.OpeningBalance + batch.TotalCredits - batch.TotalDebits != batch.ClosingBalance ||
                            !string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException($"Bank source {expected.SourceCode} has an unauthenticated, incomplete, discontinuous or invalid statement batch.");
                        coveredUntil = batch.PeriodEnd;
                        statementDebits += batch.TotalDebits;
                        statementCredits += batch.TotalCredits;
                    }
                if (coveredUntil != periodEnd)
                        throw new InvalidOperationException($"Bank source {expected.SourceCode} statements do not cover the complete reporting period without gaps.");
                for (var i = 1; i < statementBatches.Count; i++)
                    {
                        if (statementBatches[i - 1].ClosingBalance != statementBatches[i].OpeningBalance)
                            throw new InvalidOperationException($"Bank source {expected.SourceCode} consecutive statement opening and closing balances do not agree.");
                    }

                var batchIds = statementBatches.Select(x => x.Id).ToArray();
                var statementRows = await _db.BankStatementImportedTransactions.Where(x =>
                    x.CompanyId == companyId && batchIds.Contains(x.ImportBatchId)).ToListAsync(ct);
                var statementBatchById = statementBatches.ToDictionary(x => x.Id);
                if (statementRows.Count != statementBatches.Sum(x => x.TransactionCount))
                    throw new InvalidOperationException($"Bank source {expected.SourceCode} imported row count does not match the immutable statement batch count.");
                var invalidStatementRow = statementRows.FirstOrDefault(x =>
                {
                    var sourceBatch = statementBatchById[x.ImportBatchId];
                    return
                        (x.Status == BankStatementImportedTransactionStatus.Matched &&
                            (!x.MatchedBankTransactionId.HasValue || !x.MatchedBy.HasValue || !x.MatchedAt.HasValue ||
                             x.MatchedBy == sourceBatch.UploadedBy ||
                             x.MatchedBy == sourceBatch.AuthenticatedBy ||
                             x.MatchedBy == sourceBatch.CompletenessCertifiedBy)) ||
                        (x.Status == BankStatementImportedTransactionStatus.Excluded &&
                            (!x.ExcludedBy.HasValue || !x.ExcludedAt.HasValue ||
                             string.IsNullOrWhiteSpace(x.ExclusionReason) ||
                             x.ExcludedBy == sourceBatch.UploadedBy ||
                             x.ExcludedBy == sourceBatch.AuthenticatedBy ||
                             x.ExcludedBy == sourceBatch.CompletenessCertifiedBy)) ||
                        (x.Status != BankStatementImportedTransactionStatus.Matched &&
                         x.Status != BankStatementImportedTransactionStatus.Excluded);
                });
                if (invalidStatementRow != null)
                {
                    var sourceBatch = statementBatchById[invalidStatementRow.ImportBatchId];
                    throw new InvalidOperationException($"Bank source {expected.SourceCode} statement row {invalidStatementRow.Id} has status {invalidStatementRow.Status}; matchedBy={invalidStatementRow.MatchedBy}, excludedBy={invalidStatementRow.ExcludedBy}, uploader={sourceBatch.UploadedBy}, authenticator={sourceBatch.AuthenticatedBy}, completenessCertifier={sourceBatch.CompletenessCertifiedBy}.");
                }
                var matched = statementRows.Where(x => x.Status == BankStatementImportedTransactionStatus.Matched)
                    .ToDictionary(x => x.Id, x => x.MatchedBankTransactionId!.Value);
                if (rows.Any(x => !x.IsReconciled || !x.MatchedStatementLineHash.HasValue ||
                    !matched.TryGetValue(x.MatchedStatementLineHash.Value, out var bankTransactionId) ||
                    bankTransactionId != x.Id) || matched.Count != rows.Count)
                    throw new InvalidOperationException($"Bank source {expected.SourceCode} statement matches do not cover the complete live bank-transaction population.");
                var statementDebitsFromRows = statementRows.Sum(x => x.Debit);
                var statementCreditsFromRows = statementRows.Sum(x => x.Credit);
                if (statementDebits != statementDebitsFromRows ||
                    statementCredits != statementCreditsFromRows)
                    throw new InvalidOperationException($"Bank source {expected.SourceCode} statement totals no longer agree with the retained transaction rows.");

                var records = rows.ToDictionary(x => x.Id, x => new ExpectedCashSourceRecord(
                    Math.Max(x.Debit, x.Credit),
                    string.IsNullOrWhiteSpace(x.Reference) ? x.Id.ToString("N") : x.Reference!,
                    x.TransactionDate, account.Currency, x.JournalEntryId, x.IsReconciled));
                foreach (var excluded in statementRows.Where(x =>
                    x.Status == BankStatementImportedTransactionStatus.Excluded))
                {
                    records.Add(excluded.Id, new ExpectedCashSourceRecord(
                        Math.Max(excluded.Debit, excluded.Credit),
                        string.IsNullOrWhiteSpace(excluded.Reference)
                            ? excluded.ExternalTransactionId : excluded.Reference!,
                        excluded.TransactionDate, excluded.Currency, null, false, true));
                }
                return new ExpectedCashSourcePopulation(records.Keys.ToHashSet(), records,
                    records.Values.Sum(x => x.Amount),
                    string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase),
                    statementRows.Sum(x => x.Credit - x.Debit),
                    statementBatches[0].OpeningBalance, statementBatches[^1].ClosingBalance);
            }

            if (expected.SourceKind == "ReceivablesControl")
            {
                var controlCurrency = await _db.GlAccounts.Where(x => x.Id == sourceId &&
                    x.CompanyId == companyId && x.Type == GlAccountType.Asset)
                    .Select(x => x.Currency).SingleOrDefaultAsync(ct);
                if (string.IsNullOrWhiteSpace(controlCurrency))
                    throw new InvalidOperationException($"Receivables control account for {expected.SourceCode} is not a valid asset account in this company.");
                if (!await _db.Customers.AnyAsync(x => x.CompanyId == companyId && x.ArAccountId == sourceId, ct))
                    throw new InvalidOperationException($"Receivables control account for {expected.SourceCode} is not mapped to any customer subledger.");
                var rows = await _db.ArReceipts.Where(x => x.CompanyId == companyId &&
                    x.ReceiptDate >= periodStart && x.ReceiptDate < periodEnd &&
                    _db.Customers.Any(c => c.Id == x.CustomerId && c.CompanyId == companyId &&
                        c.ArAccountId == sourceId))
                    .Select(x => new { x.Id, x.Amount, x.Currency, x.ReceiptNo, x.ReceiptDate, x.JournalEntryId })
                    .ToListAsync(ct);
                var records = rows.ToDictionary(x => x.Id, x => new ExpectedCashSourceRecord(
                    x.Amount, string.IsNullOrWhiteSpace(x.ReceiptNo) ? x.Id.ToString("N") : x.ReceiptNo,
                    x.ReceiptDate, x.Currency, x.JournalEntryId, true));
                var normalisedControlCurrency = controlCurrency.Trim().ToUpperInvariant();
                var openingGl = await GetControlGlBalanceAsync(
                    companyId, sourceId, normalisedControlCurrency, periodStart, liability: false, ct: ct);
                var closingGl = await GetControlGlBalanceAsync(
                    companyId, sourceId, normalisedControlCurrency, periodEnd, liability: false, ct);
                return new ExpectedCashSourcePopulation(records.Keys.ToHashSet(), records,
                    rows.Sum(x => x.Amount),
                    string.Equals(normalisedControlCurrency, currency, StringComparison.OrdinalIgnoreCase) &&
                    rows.All(x => string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase)),
                    null, openingGl, closingGl);
            }

            if (expected.SourceKind == "PayablesControl")
            {
                var controlCurrency = await _db.GlAccounts.Where(x => x.Id == sourceId &&
                    x.CompanyId == companyId && x.Type == GlAccountType.Liability)
                    .Select(x => x.Currency).SingleOrDefaultAsync(ct);
                if (string.IsNullOrWhiteSpace(controlCurrency))
                    throw new InvalidOperationException($"Payables control account for {expected.SourceCode} is not a valid liability account in this company.");
                if (!await _db.Suppliers.AnyAsync(x => x.CompanyId == companyId && x.ApAccountId == sourceId, ct))
                    throw new InvalidOperationException($"Payables control account for {expected.SourceCode} is not mapped to any supplier subledger.");
                var rows = await _db.ApPayments.Where(x => x.CompanyId == companyId &&
                    x.PaymentDate >= periodStart && x.PaymentDate < periodEnd &&
                    _db.Suppliers.Any(s => s.Id == x.SupplierId && s.CompanyId == companyId &&
                        s.ApAccountId == sourceId))
                    .Select(x => new { x.Id, x.Amount, x.Currency, x.PaymentNo, x.PaymentDate, x.JournalEntryId })
                    .ToListAsync(ct);
                var records = rows.ToDictionary(x => x.Id, x => new ExpectedCashSourceRecord(
                    x.Amount, string.IsNullOrWhiteSpace(x.PaymentNo) ? x.Id.ToString("N") : x.PaymentNo,
                    x.PaymentDate, x.Currency, x.JournalEntryId, true));
                var normalisedControlCurrency = controlCurrency.Trim().ToUpperInvariant();
                var openingGl = await GetControlGlBalanceAsync(
                    companyId, sourceId, normalisedControlCurrency, periodStart, liability: true, ct: ct);
                var closingGl = await GetControlGlBalanceAsync(
                    companyId, sourceId, normalisedControlCurrency, periodEnd, liability: true, ct);
                return new ExpectedCashSourcePopulation(records.Keys.ToHashSet(), records,
                    rows.Sum(x => x.Amount),
                    string.Equals(normalisedControlCurrency, currency, StringComparison.OrdinalIgnoreCase) &&
                    rows.All(x => string.Equals(x.Currency, currency, StringComparison.OrdinalIgnoreCase)),
                    null, openingGl, closingGl);
            }

            throw new InvalidOperationException($"Source kind {expected.SourceKind} has no configured source adapter.");
        }

        private async Task<bool> IsCurrentCashSourceReconciliationAsync(
            Guid companyId, PublicSectorExpectedCashSource expected,
            PublicSectorCashSourceSubmission submission, ExpectedCashSourcePopulation population,
            CancellationToken ct)
        {
            if (!AreCashSourceSubmissionBalancesReconciled(expected,
                submission.OpeningBalance, submission.ClosingBalance, population))
                return false;
            var lines = await _db.PublicSectorCashSourceReconciliationLines.Where(x =>
                x.CompanyId == companyId && x.CashSourceSubmissionId == submission.Id).ToListAsync(ct);
            var groups = lines.GroupBy(x => x.SourceRecordId).ToList();
            if (groups.Count != submission.RecordCount ||
                !population.RecordIds.SetEquals(groups.Select(x => x.Key)) ||
                groups.Any(group => !population.Records.ContainsKey(group.Key)))
                return false;

            var expectedActualSourceKind = expected.SourceKind switch
            {
                "BankAccount" => PublicSectorBudgetActualSourceKind.BankTransaction,
                "ReceivablesControl" => PublicSectorBudgetActualSourceKind.ArReceipt,
                "PayablesControl" => PublicSectorBudgetActualSourceKind.ApPayment,
                "ExternalCashbook" => PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction,
                _ => (PublicSectorBudgetActualSourceKind?)null
            };
            if (!expectedActualSourceKind.HasValue) return false;

            foreach (var group in groups)
            {
                var source = population.Records[group.Key];
                if (source.Amount <= 0m || source.EffectiveDate < submission.PeriodStart ||
                    source.EffectiveDate >= submission.PeriodEnd ||
                    !string.Equals(source.Currency, submission.Currency, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (group.Any(line => line.SourceAmount != source.Amount ||
                    !string.Equals(line.SourceReference, source.Reference, StringComparison.Ordinal)))
                    return false;

                if (source.IsExternalStatementExclusion)
                {
                    if (group.Count() != 1 || group.Any(line => !line.IsExcluded ||
                        line.BudgetExecutionActualId.HasValue || line.AllocatedAmount != 0m ||
                        string.IsNullOrWhiteSpace(line.ExclusionReason)))
                        return false;
                    continue;
                }

                if (expected.SourceKind != "ExternalCashbook" &&
                    (!source.JournalEntryId.HasValue ||
                     (expected.SourceKind == "BankAccount" && !source.IsReconciled) ||
                     !await _db.JournalEntries.AnyAsync(j => j.Id == source.JournalEntryId.Value &&
                         j.CompanyId == companyId && j.Status == JournalStatus.Posted, ct)))
                    return false;

                if (group.Any(line => line.IsExcluded))
                {
                    if (group.Count() != 1 || group.Any(line => !line.IsExcluded ||
                        line.BudgetExecutionActualId.HasValue || line.AllocatedAmount != 0m ||
                        string.IsNullOrWhiteSpace(line.ExclusionReason)))
                        return false;
                    continue;
                }

                if (group.Any(line => line.IsExcluded || !line.BudgetExecutionActualId.HasValue) ||
                    group.Sum(line => line.AllocatedAmount) != source.Amount)
                    return false;

                if (source.ReversalActualId.HasValue)
                {
                    if (group.Count() != 1) return false;
                    var line = group.Single();
                    var actual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                        x.Id == line.BudgetExecutionActualId!.Value && x.CompanyId == companyId, ct);
                    if (actual == null || actual.Id != source.ReversalActualId.Value ||
                        actual.Status != PublicSectorBudgetActualStatus.Certified ||
                        actual.BudgetVersionId != submission.BudgetVersionId ||
                        actual.SourceKind != expectedActualSourceKind.Value ||
                        actual.ReversalSourceRecordId != group.Key ||
                        !actual.ReversalOfId.HasValue ||
                        actual.SourceAmount != line.AllocatedAmount ||
                        actual.SourceAmount <= 0m ||
                        !string.Equals(actual.Currency, source.Currency, StringComparison.OrdinalIgnoreCase))
                        return false;
                    var originalActual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                        x.Id == actual.ReversalOfId.Value && x.CompanyId == companyId, ct);
                    var reversalRow = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                        x.Id == group.Key && x.CompanyId == companyId, ct);
                    if (originalActual == null || reversalRow == null ||
                        reversalRow.TransactionDate.Date != source.EffectiveDate.Date ||
                        !string.Equals(GetExternalCashbookActualSourceReference(reversalRow), source.Reference, StringComparison.Ordinal))
                        return false;
                    await ValidateExternalCashbookBudgetActualReversalAsync(companyId, originalActual, actual, ct);
                    if (!await IsCertifiedCashActualSourceValidAsync(companyId, actual, ct))
                        return false;
                }
                else
                {
                    foreach (var line in group)
                    {
                        var actual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                            x.Id == line.BudgetExecutionActualId!.Value && x.CompanyId == companyId, ct);
                        var hasCertifiedCompensatingReversal = actual != null &&
                            actual.Status == PublicSectorBudgetActualStatus.Reversed &&
                            await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                                x.CompanyId == companyId && x.ReversalOfId == actual.Id &&
                                x.Status == PublicSectorBudgetActualStatus.Certified, ct);
                        if (actual == null ||
                            (actual.Status != PublicSectorBudgetActualStatus.Certified && !hasCertifiedCompensatingReversal) ||
                            actual.BudgetVersionId != submission.BudgetVersionId ||
                            actual.SourceKind != expectedActualSourceKind.Value ||
                            actual.SourceRecordId != group.Key || actual.SourceAmount != line.AllocatedAmount ||
                            actual.SourceAmount <= 0m || actual.SourceDate.Date != source.EffectiveDate.Date ||
                            actual.EffectiveDate.Date != source.EffectiveDate.Date ||
                            !string.Equals(actual.SourceReference, source.Reference, StringComparison.Ordinal) ||
                            !string.Equals(actual.Currency, source.Currency, StringComparison.OrdinalIgnoreCase) ||
                            !await IsCertifiedCashActualSourceValidAsync(companyId, actual, ct))
                            return false;
                    }
                }
            }
            return true;
        }

        public async Task<IReadOnlyList<(string SourceKind, Guid SourceRecordId)>> GetReviewedCashSourceExclusionsAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            var latestSubmissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId).ToListAsync(ct))
                .GroupBy(x => x.ExpectedCashSourceId)
                .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First())
                .Where(x => x.Status == "Reviewed" && x.RecordLevelStatus == "Reviewed")
                .Select(x => x.Id).ToArray();
            if (latestSubmissions.Length == 0)
                return Array.Empty<(string SourceKind, Guid SourceRecordId)>();

            var rows = await (
                from line in _db.PublicSectorCashSourceReconciliationLines
                join submission in _db.PublicSectorCashSourceSubmissions
                    on line.CashSourceSubmissionId equals submission.Id
                join expected in _db.PublicSectorExpectedCashSources
                    on submission.ExpectedCashSourceId equals expected.Id
                where line.CompanyId == companyId && submission.CompanyId == companyId &&
                    expected.CompanyId == companyId && latestSubmissions.Contains(submission.Id) &&
                    line.IsExcluded
                select new { expected.SourceKind, line.SourceRecordId }
            ).ToListAsync(ct);
            return rows.Select(x => (x.SourceKind, x.SourceRecordId)).Distinct().ToList();
        }

        public async Task<bool> HasCompleteCashSourceRegisterAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct);
            if (version == null) return false;

            var sources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId).ToListAsync(ct);
            if (sources.Count == 0 || sources.Any(x => x.Status != "Approved" ||
                !x.ApprovedBy.HasValue || !x.ApprovedAt.HasValue)) return false;

            var submissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId).ToListAsync(ct))
                .GroupBy(x => x.ExpectedCashSourceId)
                .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First()).ToList();
            if (submissions.Count != sources.Count || submissions.Any(x =>
                x.Status != "Reviewed" || !x.ReviewedBy.HasValue || !x.ReviewedAt.HasValue ||
                x.RecordLevelStatus != "Reviewed" || !x.RecordLevelReviewedBy.HasValue ||
                !x.RecordLevelReviewedAt.HasValue || !x.RecordLevelSubmittedBy.HasValue ||
                !x.RecordLevelSubmittedAt.HasValue)) return false;

            var attestation = await _db.PublicSectorExpectedCashSourceRegisterAttestations
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            if (attestation == null || attestation.Status != "Certified" ||
                !attestation.CertifiedBy.HasValue || !attestation.CertifiedAt.HasValue ||
                !attestation.SubmittedBy.HasValue || !attestation.SubmittedAt.HasValue ||
                attestation.ExpectedSourceCount != sources.Count ||
                attestation.EntityScope != version.EntityScope) return false;

            foreach (var source in sources)
            {
                var submission = submissions.SingleOrDefault(x => x.ExpectedCashSourceId == source.Id);
                if (submission == null) return false;
                try
                {
                    var population = await GetExpectedCashSourcePopulationAsync(companyId, source,
                        submission.PeriodStart, submission.PeriodEnd, submission.Currency, ct);
                    if (!population.CurrencyMatches || population.RecordIds.Count != submission.RecordCount ||
                        population.ControlTotal != submission.ControlTotal ||
                        (population.NetMovement.HasValue &&
                            submission.OpeningBalance + population.NetMovement.Value != submission.ClosingBalance) ||
                        !await IsCurrentCashSourceReconciliationAsync(companyId, source, submission, population, ct))
                        return false;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
            return true;
        }

        public async Task<IReadOnlyList<PublicSectorExpectedCashSource>> GetExpectedCashSourcesAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            return await _db.PublicSectorExpectedCashSources
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId)
                .OrderBy(x => x.SourceKind).ThenBy(x => x.SourceCode).ToListAsync(ct);
        }

        public Task<PublicSectorExpectedCashSource> CreateExpectedCashSourceAsync(
            Guid companyId, Guid budgetVersionId, string sourceKind, string sourceCode,
            string sourceName, string? sourceIdentifier, bool isRequired,
            DateTime effectiveFrom, DateTime effectiveTo, Guid actorId, CancellationToken ct = default,
            string? externalSourceSystemCode = null, string? externalLedgerIdentifier = null,
            string? externalAccountCode = null, string? externalCurrency = null,
            bool? externalCreditsIncreaseBalance = null, string? sourceOwnerName = null,
            string? sourceOwnerRole = null, string? sourceOwnerWorkContact = null,
            string? sourceOwnerAuthorityEvidenceReference = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateExpectedCashSourceCoreAsync(companyId, budgetVersionId, sourceKind,
                    sourceCode, sourceName, sourceIdentifier, isRequired, effectiveFrom, effectiveTo,
                    actorId, token, externalSourceSystemCode, externalLedgerIdentifier, externalAccountCode,
                    externalCurrency, externalCreditsIncreaseBalance, sourceOwnerName, sourceOwnerRole,
                    sourceOwnerWorkContact, sourceOwnerAuthorityEvidenceReference);
            }, ct);
        }

        private async Task<PublicSectorExpectedCashSource> CreateExpectedCashSourceCoreAsync(
            Guid companyId, Guid budgetVersionId, string sourceKind, string sourceCode,
            string sourceName, string? sourceIdentifier, bool isRequired,
            DateTime effectiveFrom, DateTime effectiveTo, Guid actorId, CancellationToken ct = default,
            string? externalSourceSystemCode = null, string? externalLedgerIdentifier = null,
            string? externalAccountCode = null, string? externalCurrency = null,
            bool? externalCreditsIncreaseBalance = null, string? sourceOwnerName = null,
            string? sourceOwnerRole = null, string? sourceOwnerWorkContact = null,
            string? sourceOwnerAuthorityEvidenceReference = null)
        {
            if (string.IsNullOrWhiteSpace(sourceKind) || !ExpectedCashSourceKinds.Contains(sourceKind.Trim()) ||
                string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(sourceName) ||
                effectiveFrom >= effectiveTo)
                throw new InvalidOperationException("A supported source kind, source code, source name and valid effective period are required.");

            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct)
                ?? throw new InvalidOperationException("An approved cash-basis budget version is required for the expected-source register.");
            if (effectiveFrom < version.PeriodStart || effectiveTo > version.PeriodEnd)
                throw new InvalidOperationException("The expected source effective period must be contained within the approved budget reporting period.");

            var kind = ExpectedCashSourceKinds.Single(x => string.Equals(x, sourceKind.Trim(), StringComparison.OrdinalIgnoreCase));
            if (kind == "ExternalCashbook")
            {
                if (string.IsNullOrWhiteSpace(externalSourceSystemCode) || externalSourceSystemCode.Trim().Length > 80 ||
                    string.IsNullOrWhiteSpace(externalLedgerIdentifier) || externalLedgerIdentifier.Trim().Length > 160 ||
                    string.IsNullOrWhiteSpace(externalAccountCode) || externalAccountCode.Trim().Length > 100 ||
                    string.IsNullOrWhiteSpace(externalCurrency) || externalCurrency.Trim().Length != 3 ||
                    !externalCreditsIncreaseBalance.HasValue ||
                    string.IsNullOrWhiteSpace(sourceOwnerName) || sourceOwnerName.Trim().Length > 160 ||
                    string.IsNullOrWhiteSpace(sourceOwnerRole) || sourceOwnerRole.Trim().Length > 120 ||
                    string.IsNullOrWhiteSpace(sourceOwnerWorkContact) || sourceOwnerWorkContact.Trim().Length > 200 ||
                    string.IsNullOrWhiteSpace(sourceOwnerAuthorityEvidenceReference) ||
                    sourceOwnerAuthorityEvidenceReference.Trim().Length > 1000)
                    throw new InvalidOperationException("External cashbook registration requires stable source-system, ledger and account identifiers, currency and balance convention, source-owner name/role/work contact, and an authority-evidence reference.");
                if (!string.Equals(sourceCode.Trim(), externalAccountCode.Trim(), StringComparison.Ordinal))
                    throw new InvalidOperationException("The expected-source code must exactly equal the registered external account code.");
                if (!string.Equals(externalCurrency.Trim(), externalCurrency.Trim().ToUpperInvariant(), StringComparison.Ordinal))
                    throw new InvalidOperationException("External source currency must be supplied in uppercase ISO 4217 format.");
            }
            else if (!Guid.TryParse(sourceIdentifier, out _))
                throw new InvalidOperationException("Bank, receivables-control and payables-control sources require an internal BankAccount or control GL account identifier.");
            var code = sourceCode.Trim();
            if (await _db.PublicSectorExpectedCashSources.AnyAsync(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId &&
                x.SourceKind == kind && x.SourceCode == code, ct))
                throw new InvalidOperationException("An expected source with this kind and code is already registered for the budget version.");

            var item = new PublicSectorExpectedCashSource
            {
                CompanyId = companyId, BudgetVersionId = budgetVersionId,
                SourceKind = kind, SourceCode = code, SourceName = sourceName.Trim(),
                SourceIdentifier = string.IsNullOrWhiteSpace(sourceIdentifier) ? null : sourceIdentifier.Trim(),
                ExternalSourceSystemCode = kind == "ExternalCashbook" ? externalSourceSystemCode!.Trim().ToUpperInvariant() : null,
                ExternalLedgerIdentifier = kind == "ExternalCashbook" ? externalLedgerIdentifier!.Trim() : null,
                ExternalAccountCode = kind == "ExternalCashbook" ? externalAccountCode!.Trim() : null,
                ExternalCurrency = kind == "ExternalCashbook" ? externalCurrency!.Trim() : null,
                ExternalCreditsIncreaseBalance = kind == "ExternalCashbook" ? externalCreditsIncreaseBalance : null,
                SourceOwnerName = kind == "ExternalCashbook" ? sourceOwnerName!.Trim() : null,
                SourceOwnerRole = kind == "ExternalCashbook" ? sourceOwnerRole!.Trim() : null,
                SourceOwnerWorkContact = kind == "ExternalCashbook" ? sourceOwnerWorkContact!.Trim() : null,
                SourceOwnerAuthorityEvidenceReference = kind == "ExternalCashbook" ? sourceOwnerAuthorityEvidenceReference!.Trim() : null,
                SourceOwnerAuthorityReviewStatus = kind == "ExternalCashbook" ? "PendingDocumentaryReview" : "NotRequired",
                IsRequired = isRequired, EffectiveFrom = effectiveFrom, EffectiveTo = effectiveTo,
                Status = "Draft", CreatedBy = actorId
            };
            _db.PublicSectorExpectedCashSources.Add(item);
            _audit.Record(companyId, actorId, "PublicSectorExpectedCashSource.Created", "PublicSector",
                nameof(PublicSectorExpectedCashSource), item.Id, null,
                new { item.BudgetVersionId, item.SourceKind, item.SourceCode, item.SourceName,
                    item.SourceIdentifier, item.IsRequired, item.EffectiveFrom, item.EffectiveTo });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorExpectedCashSource> SubmitExpectedCashSourceAsync(
            Guid companyId, Guid sourceId, Guid actorId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                x.Id == sourceId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Expected cash source not found.");
            if (item.Status != "Draft" || item.CreatedBy != actorId)
                throw new InvalidOperationException("Only the preparer may submit a draft expected cash source.");
            item.Status = "PendingApproval";
            item.SubmittedBy = actorId;
            item.SubmittedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "PublicSectorExpectedCashSource.Submitted", "PublicSector",
                nameof(PublicSectorExpectedCashSource), item.Id, new { Status = "Draft" },
                new { item.Status, item.SubmittedBy, item.SubmittedAt });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorExpectedCashSource> ApproveExpectedCashSourceAsync(
            Guid companyId, Guid sourceId, Guid approverId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                x.Id == sourceId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Expected cash source not found.");
            if (item.Status != "PendingApproval")
                throw new InvalidOperationException("Only a pending expected cash source can be approved.");
            if (item.CreatedBy == approverId || item.SubmittedBy == approverId)
                throw new InvalidOperationException("The preparer or submitter cannot approve their own expected cash source.");
            if (item.SourceKind == "ExternalCashbook")
            {
                if (string.IsNullOrWhiteSpace(item.SourceOwnerAuthorityEvidenceReference) ||
                    string.IsNullOrWhiteSpace(item.SourceOwnerName) ||
                    string.IsNullOrWhiteSpace(item.SourceOwnerRole) ||
                    string.IsNullOrWhiteSpace(item.SourceOwnerWorkContact))
                    throw new InvalidOperationException("External cashbook source-owner authority evidence is incomplete and cannot be approved.");
                item.SourceOwnerAuthorityReviewStatus = "DocumentaryEvidenceReviewed";
                item.SourceOwnerAuthorityReviewedBy = approverId;
                item.SourceOwnerAuthorityReviewedAt = DateTime.UtcNow;
            }
            item.Status = "Approved";
            item.ApprovedBy = approverId;
            item.ApprovedAt = DateTime.UtcNow;
            _audit.Record(companyId, approverId, "PublicSectorExpectedCashSource.Approved", "PublicSector",
                nameof(PublicSectorExpectedCashSource), item.Id, new { Status = "PendingApproval" },
                new { item.Status, item.ApprovedBy, item.ApprovedAt,
                    item.SourceOwnerAuthorityReviewStatus, item.SourceOwnerAuthorityReviewedBy,
                    item.SourceOwnerAuthorityReviewedAt, item.SourceOwnerAuthorityEvidenceReference });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<IReadOnlyList<PublicSectorCashSourceSubmission>> GetCashSourceSubmissionsAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            return await _db.PublicSectorCashSourceSubmissions
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId)
                .OrderBy(x => x.PeriodStart).ThenBy(x => x.CreatedAt).ToListAsync(ct);
        }

        public Task<PublicSectorCashSourceSubmission> CreateCashSourceSubmissionAsync(
            Guid companyId, Guid expectedSourceId, int recordCount, decimal controlTotal,
            decimal openingBalance, decimal closingBalance, string currency,
            string evidenceReference, Guid actorId, CancellationToken ct = default,
            string? revisionReason = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateCashSourceSubmissionCoreAsync(companyId, expectedSourceId, recordCount,
                    controlTotal, openingBalance, closingBalance, currency, evidenceReference,
                    actorId, token, revisionReason);
            }, ct);
        }

        private async Task<PublicSectorCashSourceSubmission> CreateCashSourceSubmissionCoreAsync(
            Guid companyId, Guid expectedSourceId, int recordCount, decimal controlTotal,
            decimal openingBalance, decimal closingBalance, string currency,
            string evidenceReference, Guid actorId, CancellationToken ct = default,
            string? revisionReason = null)
        {
            if (recordCount < 0 || string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3 ||
                string.IsNullOrWhiteSpace(evidenceReference))
                throw new InvalidOperationException("A non-negative record count, three-letter currency and evidence reference are required.");

            var source = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                x.Id == expectedSourceId && x.CompanyId == companyId && x.Status == "Approved", ct)
                ?? throw new InvalidOperationException("An approved expected cash source is required before submitting source controls.");
            var previousSubmission = await _db.PublicSectorCashSourceSubmissions
                .Where(x => x.CompanyId == companyId && x.ExpectedCashSourceId == source.Id)
                .OrderByDescending(x => x.SubmissionRevision).FirstOrDefaultAsync(ct);
            if (previousSubmission != null)
            {
                var previousCanBeSuperseded = previousSubmission.Status == "Rejected" ||
                    previousSubmission.RecordLevelStatus == "Rejected" ||
                    (previousSubmission.Status == "Reviewed" &&
                        previousSubmission.RecordLevelStatus != "PendingReview");
                if (!previousCanBeSuperseded)
                    throw new InvalidOperationException("A source submission is still in draft or review. Complete or reject that review before preparing a new revision.");
                if (string.IsNullOrWhiteSpace(revisionReason))
                    throw new InvalidOperationException("A documented reason is required for every replacement source-submission revision.");
            }

            if (controlTotal < 0m)
                throw new InvalidOperationException("A source activity control total cannot be negative.");
            var normalisedCurrency = currency.Trim().ToUpperInvariant();
            var population = await GetExpectedCashSourcePopulationAsync(companyId, source,
                source.EffectiveFrom, source.EffectiveTo, normalisedCurrency, ct);
            if (population.RecordIds.Count != recordCount || population.ControlTotal != controlTotal ||
                !population.CurrencyMatches ||
                (population.NetMovement.HasValue && openingBalance + population.NetMovement.Value != closingBalance) ||
                !AreCashSourceSubmissionBalancesReconciled(source, openingBalance, closingBalance, population))
                throw new InvalidOperationException("The submitted record count, control total, currency or opening-to-closing balance movement does not agree with the live registered source population.");

            var item = new PublicSectorCashSourceSubmission
            {
                CompanyId = companyId, ExpectedCashSourceId = source.Id, BudgetVersionId = source.BudgetVersionId,
                SubmissionRevision = (previousSubmission?.SubmissionRevision ?? 0) + 1,
                PeriodStart = source.EffectiveFrom, PeriodEnd = source.EffectiveTo, RecordCount = recordCount,
                ControlTotal = controlTotal, OpeningBalance = openingBalance, ClosingBalance = closingBalance,
                Currency = normalisedCurrency, EvidenceReference = evidenceReference.Trim(),
                Status = "Draft", CreatedBy = actorId
            };
            _db.PublicSectorCashSourceSubmissions.Add(item);
            _audit.Record(companyId, actorId, "PublicSectorCashSourceSubmission.Created", "PublicSector",
                nameof(PublicSectorCashSourceSubmission), item.Id,
                previousSubmission == null ? null : new
                {
                    PreviousSubmissionId = previousSubmission.Id,
                    previousSubmission.SubmissionRevision,
                    previousSubmission.Status,
                    previousSubmission.RecordLevelStatus
                },
                new { item.ExpectedCashSourceId, item.BudgetVersionId, item.SubmissionRevision, item.PeriodStart, item.PeriodEnd,
                    item.RecordCount, item.ControlTotal, item.OpeningBalance, item.ClosingBalance,
                    item.Currency, item.EvidenceReference,
                    RevisionReason = string.IsNullOrWhiteSpace(revisionReason) ? null : revisionReason.Trim() });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorCashSourceSubmission> SubmitCashSourceSubmissionAsync(
            Guid companyId, Guid submissionId, Guid actorId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorCashSourceSubmissions.FirstOrDefaultAsync(x =>
                x.Id == submissionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash source submission not found.");
            if (item.Status != "Draft" || item.CreatedBy != actorId)
                throw new InvalidOperationException("Only the preparer may submit a draft cash source submission.");
            item.Status = "PendingReview";
            item.SubmittedBy = actorId;
            item.SubmittedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "PublicSectorCashSourceSubmission.Submitted", "PublicSector",
                nameof(PublicSectorCashSourceSubmission), item.Id, new { Status = "Draft" },
                new { item.Status, item.SubmittedBy, item.SubmittedAt });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorCashSourceSubmission> ReviewCashSourceSubmissionAsync(
            Guid companyId, Guid submissionId, Guid reviewerId, bool accepted,
            string? reviewNote, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorCashSourceSubmissions.FirstOrDefaultAsync(x =>
                x.Id == submissionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash source submission not found.");
            if (item.Status != "PendingReview")
                throw new InvalidOperationException("Only a pending cash source submission can be reviewed.");
            if (item.CreatedBy == reviewerId || item.SubmittedBy == reviewerId)
                throw new InvalidOperationException("The preparer or submitter cannot independently review their own cash source submission.");
            if (!accepted && string.IsNullOrWhiteSpace(reviewNote))
                throw new InvalidOperationException("A reason is required when rejecting a cash source submission.");
            if (accepted)
            {
                var expected = await _db.PublicSectorExpectedCashSources.FirstAsync(x =>
                    x.Id == item.ExpectedCashSourceId && x.CompanyId == companyId, ct);
                var population = await GetExpectedCashSourcePopulationAsync(companyId, expected,
                    item.PeriodStart, item.PeriodEnd, item.Currency, ct);
                if (population.RecordIds.Count != item.RecordCount ||
                    population.ControlTotal != item.ControlTotal || !population.CurrencyMatches ||
                    (population.NetMovement.HasValue &&
                        item.OpeningBalance + population.NetMovement.Value != item.ClosingBalance) ||
                    !AreCashSourceSubmissionBalancesReconciled(expected,
                        item.OpeningBalance, item.ClosingBalance, population))
                    throw new InvalidOperationException("The live source population no longer agrees with the submitted record count, control total, currency or opening-to-closing balance movement.");
            }

            item.Status = accepted ? "Reviewed" : "Rejected";
            item.ReviewedBy = reviewerId;
            item.ReviewedAt = DateTime.UtcNow;
            item.ReviewNote = string.IsNullOrWhiteSpace(reviewNote) ? null : reviewNote.Trim();
            _audit.Record(companyId, reviewerId, "PublicSectorCashSourceSubmission.Reviewed", "PublicSector",
                nameof(PublicSectorCashSourceSubmission), item.Id, new { Status = "PendingReview" },
                new { item.Status, item.ReviewedBy, item.ReviewedAt, item.ReviewNote });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<IReadOnlyList<PublicSectorCashSourceReconciliationLine>> GetCashSourceReconciliationLinesAsync(
            Guid companyId, Guid submissionId, CancellationToken ct = default)
        {
            return await _db.PublicSectorCashSourceReconciliationLines
                .Where(x => x.CompanyId == companyId && x.CashSourceSubmissionId == submissionId)
                .OrderBy(x => x.SourceRecordId).ThenBy(x => x.BudgetExecutionActualId)
                .ToListAsync(ct);
        }

        public async Task<PublicSectorCashSourceReconciliationLine> AddCashSourceReconciliationLineAsync(
            Guid companyId, Guid submissionId, Guid sourceRecordId, string sourceReference,
            Guid? actualId, bool isExcluded, string? exclusionReason, Guid actorId,
            CancellationToken ct = default)
        {
            var submission = await _db.PublicSectorCashSourceSubmissions.FirstOrDefaultAsync(x =>
                x.Id == submissionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash source submission not found.");
            if (submission.Status != "Reviewed" || submission.RecordLevelStatus != "NotStarted")
                throw new InvalidOperationException("Transaction mappings can only be added after source controls are reviewed and before record-level reconciliation is submitted.");
            if (sourceRecordId == Guid.Empty || string.IsNullOrWhiteSpace(sourceReference))
                throw new InvalidOperationException("A source record identifier and source reference are required.");

            var expected = await _db.PublicSectorExpectedCashSources.FirstOrDefaultAsync(x =>
                x.Id == submission.ExpectedCashSourceId && x.CompanyId == companyId && x.Status == "Approved", ct)
                ?? throw new InvalidOperationException("The approved expected source for this submission is unavailable.");
            var sourceKind = expected.SourceKind switch
            {
                "BankAccount" => PublicSectorBudgetActualSourceKind.BankTransaction,
                "ReceivablesControl" => PublicSectorBudgetActualSourceKind.ArReceipt,
                "PayablesControl" => PublicSectorBudgetActualSourceKind.ApPayment,
                "ExternalCashbook" => PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction,
                _ => throw new InvalidOperationException("Cashbook sources require a separately configured adapter and cannot yet be reconciled to these source types.")
            };

            decimal sourceAmount;
            DateTime sourceDate;
            string sourceCurrency;
            string expectedSourceReference;
            Guid? sourceJournalEntryId;
            Guid? linkedReversalActualId = null;
            if (sourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
            {
                var row = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The external cashbook transaction does not exist in this company.");
                var batch = await _db.ExternalCashbookImportBatches.FirstOrDefaultAsync(x =>
                    x.Id == row.ImportBatchId && x.CompanyId == companyId &&
                    x.ExpectedCashSourceId == expected.Id && x.Status == ExternalCashbookImportStatus.Authenticated, ct)
                    ?? throw new InvalidOperationException("The transaction is not part of an authenticated batch for this registered source.");
                if (row.IsReversal)
                {
                    linkedReversalActualId = await _db.PublicSectorBudgetExecutionActuals
                        .Where(x => x.CompanyId == companyId &&
                            x.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                            x.ReversalSourceRecordId == row.Id &&
                            x.ReversalOfId.HasValue &&
                            x.Status == PublicSectorBudgetActualStatus.Certified)
                        .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
                    if (row.Status != ExternalCashbookTransactionStatus.Imported || !linkedReversalActualId.HasValue)
                        throw new InvalidOperationException("A cashbook reversal row must remain unmatched and link to its independently certified compensating actual before it can be reconciled.");
                }
                var pendingTransferPair = await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
                    x.CompanyId == companyId && x.Status == ExternalCashbookTransferPairStatus.PendingApproval &&
                    (x.FromTransactionId == row.Id || x.ToTransactionId == row.Id), ct);
                if (pendingTransferPair)
                    throw new InvalidOperationException("A pending transfer-pair proposal must be decided before its source row can be reconciled.");
                var transferPaired = await _db.ExternalCashbookTransferPairs.AnyAsync(x =>
                    x.CompanyId == companyId && x.Status == ExternalCashbookTransferPairStatus.Approved &&
                    (x.FromTransactionId == row.Id || x.ToTransactionId == row.Id), ct);
                var duplicateOrExcluded = row.Status != ExternalCashbookTransactionStatus.Imported || transferPaired;
                if (duplicateOrExcluded != isExcluded)
                    throw new InvalidOperationException("Rows matched to bank/AR/AP or independently excluded must be recorded as exclusions; only unmatched rows can be allocated to budget actuals.");
                if (row.Status == ExternalCashbookTransactionStatus.Excluded &&
                    (!row.ExcludedBy.HasValue || !row.ExcludedAt.HasValue || string.IsNullOrWhiteSpace(row.ExclusionReason) ||
                     row.ExcludedBy == batch.UploadedBy || row.ExcludedBy == batch.IndependentlyReviewedBy))
                    throw new InvalidOperationException("The cashbook exclusion is missing independent evidence or segregation-of-duties controls.");
                if (row.Status is ExternalCashbookTransactionStatus.MatchedToBank or ExternalCashbookTransactionStatus.MatchedToArReceipt or ExternalCashbookTransactionStatus.MatchedToApPayment)
                {
                    if (!row.MatchedBy.HasValue || !row.MatchedAt.HasValue ||
                        row.MatchedBy == batch.UploadedBy || row.MatchedBy == batch.IndependentlyReviewedBy)
                        throw new InvalidOperationException("The corroborating match lacks independent matching evidence.");
                }
                sourceAmount = Math.Max(row.Debit, row.Credit);
                sourceDate = row.TransactionDate;
                expectedSourceReference = string.IsNullOrWhiteSpace(row.SourceDocumentReference) ? row.ExternalTransactionId : row.SourceDocumentReference;
                sourceJournalEntryId = null;
                sourceCurrency = row.Currency;
            }
            else if (sourceKind == PublicSectorBudgetActualSourceKind.BankTransaction)
            {
                var source = await _db.BankTransactions.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The bank transaction does not exist in this company.");
                sourceAmount = Math.Max(source.Debit, source.Credit);
                sourceDate = source.TransactionDate;
                expectedSourceReference = string.IsNullOrWhiteSpace(source.Reference)
                    ? source.Id.ToString("N") : source.Reference!;
                sourceJournalEntryId = source.JournalEntryId;
                sourceCurrency = await _db.BankAccounts.Where(x => x.Id == source.BankAccountId && x.CompanyId == companyId)
                    .Select(x => x.Currency).SingleOrDefaultAsync(ct)
                    ?? throw new InvalidOperationException("The bank account currency is unavailable.");
                if (source.Debit > 0m && source.Credit > 0m || sourceAmount <= 0m)
                    throw new InvalidOperationException("The bank transaction must contain one positive debit or credit amount.");
                if (!Guid.TryParse(expected.SourceIdentifier, out var bankAccountId) || source.BankAccountId != bankAccountId)
                    throw new InvalidOperationException("The bank transaction does not belong to the registered expected bank account.");
            }
            else if (sourceKind == PublicSectorBudgetActualSourceKind.ArReceipt)
            {
                var source = await _db.ArReceipts.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The AR receipt does not exist in this company.");
                if (!Guid.TryParse(expected.SourceIdentifier, out var receivablesControlId) ||
                    !await _db.Customers.AnyAsync(x => x.Id == source.CustomerId && x.CompanyId == companyId &&
                        x.ArAccountId == receivablesControlId, ct))
                    throw new InvalidOperationException("The AR receipt does not belong to the registered receivables control account.");
                sourceAmount = source.Amount;
                sourceDate = source.ReceiptDate;
                expectedSourceReference = string.IsNullOrWhiteSpace(source.ReceiptNo)
                    ? source.Id.ToString("N") : source.ReceiptNo;
                sourceJournalEntryId = source.JournalEntryId;
                sourceCurrency = source.Currency;
            }
            else
            {
                var source = await _db.ApPayments.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The AP payment does not exist in this company.");
                if (!Guid.TryParse(expected.SourceIdentifier, out var payablesControlId) ||
                    !await _db.Suppliers.AnyAsync(x => x.Id == source.SupplierId && x.CompanyId == companyId &&
                        x.ApAccountId == payablesControlId, ct))
                    throw new InvalidOperationException("The AP payment does not belong to the registered payables control account.");
                sourceAmount = source.Amount;
                sourceDate = source.PaymentDate;
                expectedSourceReference = string.IsNullOrWhiteSpace(source.PaymentNo)
                    ? source.Id.ToString("N") : source.PaymentNo;
                sourceJournalEntryId = source.JournalEntryId;
                sourceCurrency = source.Currency;
            }

            if (!string.Equals(sourceReference.Trim(), expectedSourceReference, StringComparison.Ordinal))
                throw new InvalidOperationException("The supplied source reference does not match the company-owned source record.");
            if (sourceDate < submission.PeriodStart || sourceDate >= submission.PeriodEnd)
                throw new InvalidOperationException("The source record falls outside the submitted reporting period.");
            if (sourceKind != PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                (!sourceJournalEntryId.HasValue || !await _db.JournalEntries.AnyAsync(j =>
                    j.Id == sourceJournalEntryId.Value && j.CompanyId == companyId &&
                    j.Status == JournalStatus.Posted, ct)))
                throw new InvalidOperationException("Only source records linked to a posted settlement journal can be allocated or excluded from the cash-basis budget population.");
            if (!string.Equals(sourceCurrency, submission.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The source record currency must match the reviewed source submission currency; no implicit FX conversion is permitted.");
            if (isExcluded)
            {
                if (actualId.HasValue || string.IsNullOrWhiteSpace(exclusionReason))
                    throw new InvalidOperationException("An exclusion must not reference a budget actual and must include a reason.");
                if (await _db.PublicSectorCashSourceReconciliationLines.AnyAsync(x =>
                    x.CompanyId == companyId && x.CashSourceSubmissionId == submissionId &&
                    x.SourceRecordId == sourceRecordId, ct))
                    throw new InvalidOperationException("A source record already has an allocation or exclusion.");
            }
            else
            {
                if (!actualId.HasValue || !string.IsNullOrWhiteSpace(exclusionReason))
                    throw new InvalidOperationException("An allocated source record must reference a certified actual and cannot carry an exclusion reason.");
                var actual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                    x.Id == actualId.Value && x.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The budget execution actual does not exist in this company.");
                if (sourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    linkedReversalActualId.HasValue)
                {
                    if (actual.Id != linkedReversalActualId.Value ||
                        actual.Status != PublicSectorBudgetActualStatus.Certified ||
                        actual.BudgetVersionId != submission.BudgetVersionId ||
                        actual.SourceKind != sourceKind ||
                        actual.ReversalSourceRecordId != sourceRecordId ||
                        !actual.ReversalOfId.HasValue ||
                        actual.Currency != submission.Currency ||
                        actual.SourceAmount != sourceAmount)
                        throw new InvalidOperationException("A cashbook reversal row must map to its certified compensating actual, not to a positive actual using the reversal row as its source.");
                    var originalActual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                        x.Id == actual.ReversalOfId.Value && x.CompanyId == companyId, ct)
                        ?? throw new InvalidOperationException("The original budget actual for this cashbook reversal could not be found.");
                    var linkedReversalRow = await _db.ExternalCashbookImportedTransactions.FirstOrDefaultAsync(x =>
                        x.Id == sourceRecordId && x.CompanyId == companyId && x.IsReversal, ct);
                    if (linkedReversalRow == null ||
                        linkedReversalRow.TransactionDate != sourceDate ||
                        !string.Equals(GetExternalCashbookActualSourceReference(linkedReversalRow),
                            sourceReference.Trim(), StringComparison.Ordinal))
                        throw new InvalidOperationException("The source reconciliation reference or date does not match the authenticated reversal row.");
                    await ValidateExternalCashbookBudgetActualReversalAsync(companyId, originalActual, actual, ct);
                    if (!await IsCertifiedCashActualSourceValidAsync(companyId, actual, ct))
                        throw new InvalidOperationException("The source-linked reversal actual is no longer valid for the cashbook evidence.");
                }
                else
                {
                    var hasCertifiedCompensatingReversal = actual.Status == PublicSectorBudgetActualStatus.Reversed &&
                        await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                            x.CompanyId == companyId && x.ReversalOfId == actual.Id &&
                            x.Status == PublicSectorBudgetActualStatus.Certified, ct);
                    if ((actual.Status != PublicSectorBudgetActualStatus.Certified && !hasCertifiedCompensatingReversal) ||
                        actual.BudgetVersionId != submission.BudgetVersionId ||
                        actual.SourceKind != sourceKind || actual.SourceRecordId != sourceRecordId ||
                        actual.EffectiveDate < submission.PeriodStart || actual.EffectiveDate >= submission.PeriodEnd ||
                        actual.Currency != submission.Currency || actual.SourceAmount <= 0m ||
                        !string.Equals(actual.SourceReference, sourceReference.Trim(), StringComparison.Ordinal))
                        throw new InvalidOperationException("The actual must be certified (or reversed by a certified compensating event), belong to this budget version and source record, and match the source period and currency.");
                }
                if (await _db.PublicSectorCashSourceReconciliationLines.AnyAsync(line =>
                    line.CompanyId == companyId && line.BudgetExecutionActualId == actual.Id &&
                    _db.PublicSectorCashSourceSubmissions.Any(submission =>
                        submission.Id == line.CashSourceSubmissionId && submission.CompanyId == companyId &&
                        submission.Status != "Rejected" && submission.RecordLevelStatus != "Rejected" &&
                        submission.SubmissionRevision == _db.PublicSectorCashSourceSubmissions
                            .Where(latest => latest.CompanyId == companyId &&
                                latest.ExpectedCashSourceId == submission.ExpectedCashSourceId)
                            .Max(latest => latest.SubmissionRevision)), ct))
                    throw new InvalidOperationException("A certified budget actual cannot be reconciled more than once in the latest active source revision.");
                var existing = await _db.PublicSectorCashSourceReconciliationLines.Where(x =>
                    x.CompanyId == companyId && x.CashSourceSubmissionId == submissionId &&
                    x.SourceRecordId == sourceRecordId).ToListAsync(ct);
                if (existing.Any(x => x.IsExcluded) ||
                    existing.Any(x => x.SourceAmount != sourceAmount))
                    throw new InvalidOperationException("A source record cannot mix exclusions with allocations, and its source amount must be consistent across split allocations.");
                if (existing.Any(x => x.BudgetExecutionActualId == actual.Id))
                    throw new InvalidOperationException("This actual is already allocated to the source record.");
            }

            var line = new PublicSectorCashSourceReconciliationLine
            {
                CompanyId = companyId, CashSourceSubmissionId = submissionId,
                SourceRecordId = sourceRecordId, SourceReference = sourceReference.Trim(),
                SourceAmount = sourceAmount, BudgetExecutionActualId = actualId,
                AllocatedAmount = actualId.HasValue
                    ? await _db.PublicSectorBudgetExecutionActuals.Where(x => x.Id == actualId.Value && x.CompanyId == companyId)
                        .Select(x => x.SourceAmount).SingleAsync(ct)
                    : 0m,
                IsExcluded = isExcluded,
                ExclusionReason = isExcluded ? exclusionReason!.Trim() : null,
                CreatedBy = actorId
            };
            _db.PublicSectorCashSourceReconciliationLines.Add(line);
            _audit.Record(companyId, actorId, "PublicSectorCashSourceReconciliationLine.Created", "PublicSector",
                nameof(PublicSectorCashSourceReconciliationLine), line.Id, null,
                new { line.CashSourceSubmissionId, line.SourceRecordId, line.SourceReference,
                    line.SourceAmount, line.BudgetExecutionActualId, line.AllocatedAmount,
                    line.IsExcluded, line.ExclusionReason });
            await _db.SaveChangesAsync(ct);
            return line;
        }

        public async Task<PublicSectorCashSourceSubmission> SubmitCashSourceRecordReconciliationAsync(
            Guid companyId, Guid submissionId, Guid actorId, CancellationToken ct = default)
        {
            var submission = await _db.PublicSectorCashSourceSubmissions.FirstOrDefaultAsync(x =>
                x.Id == submissionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash source submission not found.");
            if (submission.Status != "Reviewed" || submission.RecordLevelStatus != "NotStarted" ||
                submission.ReviewedBy == actorId || submission.CreatedBy == actorId)
                throw new InvalidOperationException("Only an independent record-reconciliation preparer may submit a reviewed source population.");
            var lines = await _db.PublicSectorCashSourceReconciliationLines.Where(x =>
                x.CompanyId == companyId && x.CashSourceSubmissionId == submissionId).ToListAsync(ct);
            var groups = lines.GroupBy(x => x.SourceRecordId).ToList();
            var expected = await _db.PublicSectorExpectedCashSources.FirstAsync(x =>
                x.Id == submission.ExpectedCashSourceId && x.CompanyId == companyId, ct);
            var livePopulation = await GetExpectedCashSourcePopulationAsync(companyId, expected,
                submission.PeriodStart, submission.PeriodEnd, submission.Currency, ct);
            if (!livePopulation.CurrencyMatches || livePopulation.RecordIds.Count != submission.RecordCount ||
                livePopulation.ControlTotal != submission.ControlTotal ||
                (livePopulation.NetMovement.HasValue &&
                    submission.OpeningBalance + livePopulation.NetMovement.Value != submission.ClosingBalance) ||
                !livePopulation.RecordIds.SetEquals(groups.Select(x => x.Key)))
                throw new InvalidOperationException("The record-level mapping does not match the current source-system record population and currency.");
            if (groups.Count != submission.RecordCount)
                throw new InvalidOperationException($"Record-level reconciliation has {groups.Count} distinct source records; the submitted control count is {submission.RecordCount}.");
            if (groups.Any(g => g.Select(x => x.SourceAmount).Distinct().Count() != 1 ||
                (g.Any(x => x.IsExcluded) && (g.Count() != 1 || g.Any(x => !x.IsExcluded))) ||
                (!g.Any(x => x.IsExcluded) && g.Sum(x => x.AllocatedAmount) != g.First().SourceAmount)))
                throw new InvalidOperationException("Each source record must be fully allocated across certified actuals or recorded once as an evidenced exclusion; partial and mixed mappings are not permitted.");
            if (groups.Sum(g => g.First().SourceAmount) != submission.ControlTotal)
                throw new InvalidOperationException("The distinct source-record amounts do not agree exactly with the submitted source control total.");
            if (lines.Any(x => x.IsExcluded && string.IsNullOrWhiteSpace(x.ExclusionReason)))
                throw new InvalidOperationException("Every excluded source record requires a reason.");
            submission.RecordLevelStatus = "PendingReview";
            submission.RecordLevelSubmittedBy = actorId;
            submission.RecordLevelSubmittedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "PublicSectorCashSourceSubmission.RecordReconciliationSubmitted", "PublicSector",
                nameof(PublicSectorCashSourceSubmission), submission.Id, new { RecordLevelStatus = "NotStarted" },
                new { submission.RecordLevelStatus, submission.RecordLevelSubmittedBy, submission.RecordLevelSubmittedAt,
                    DistinctSourceRecordCount = groups.Count, ReconciledControlTotal = groups.Sum(g => g.First().SourceAmount) });
            await _db.SaveChangesAsync(ct);
            return submission;
        }

        public async Task<PublicSectorCashSourceSubmission> ReviewCashSourceRecordReconciliationAsync(
            Guid companyId, Guid submissionId, Guid reviewerId, bool accepted,
            string? reviewNote, CancellationToken ct = default)
        {
            var submission = await _db.PublicSectorCashSourceSubmissions.FirstOrDefaultAsync(x =>
                x.Id == submissionId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Cash source submission not found.");
            if (submission.Status != "Reviewed" || submission.RecordLevelStatus != "PendingReview" ||
                submission.CreatedBy == reviewerId || submission.RecordLevelSubmittedBy == reviewerId ||
                submission.ReviewedBy == reviewerId)
                throw new InvalidOperationException("Record-level reconciliation requires a reviewer independent of the source preparer, source reviewer and reconciliation submitter.");
            if (!accepted && string.IsNullOrWhiteSpace(reviewNote))
                throw new InvalidOperationException("A reason is required when rejecting record-level reconciliation.");
            if (accepted)
            {
                var expected = await _db.PublicSectorExpectedCashSources.FirstAsync(x =>
                    x.Id == submission.ExpectedCashSourceId && x.CompanyId == companyId, ct);
                var population = await GetExpectedCashSourcePopulationAsync(companyId, expected,
                    submission.PeriodStart, submission.PeriodEnd, submission.Currency, ct);
                var lines = await _db.PublicSectorCashSourceReconciliationLines.Where(x =>
                    x.CompanyId == companyId && x.CashSourceSubmissionId == submissionId).ToListAsync(ct);
                if (!population.CurrencyMatches || population.RecordIds.Count != submission.RecordCount ||
                    population.ControlTotal != submission.ControlTotal ||
                    (population.NetMovement.HasValue &&
                        submission.OpeningBalance + population.NetMovement.Value != submission.ClosingBalance) ||
                    !AreCashSourceSubmissionBalancesReconciled(expected,
                        submission.OpeningBalance, submission.ClosingBalance, population) ||
                    !population.RecordIds.SetEquals(lines.Select(x => x.SourceRecordId).Distinct()) ||
                    !await IsCurrentCashSourceReconciliationAsync(companyId, expected, submission, population, ct))
                    throw new InvalidOperationException("The live source population or one or more record-level actual links changed; record-level reconciliation cannot be approved.");
            }
            submission.RecordLevelStatus = accepted ? "Reviewed" : "Rejected";
            submission.RecordLevelReviewedBy = reviewerId;
            submission.RecordLevelReviewedAt = DateTime.UtcNow;
            submission.RecordLevelReviewNote = string.IsNullOrWhiteSpace(reviewNote) ? null : reviewNote.Trim();
            _audit.Record(companyId, reviewerId, "PublicSectorCashSourceSubmission.RecordReconciliationReviewed", "PublicSector",
                nameof(PublicSectorCashSourceSubmission), submission.Id, new { RecordLevelStatus = "PendingReview" },
                new { submission.RecordLevelStatus, submission.RecordLevelReviewedBy, submission.RecordLevelReviewedAt,
                    submission.RecordLevelReviewNote });
            await _db.SaveChangesAsync(ct);
            return submission;
        }



        public async Task<PublicSectorExpectedCashSourceRegisterAttestation?> GetExpectedCashSourceRegisterAttestationAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct = default)
        {
            return await _db.PublicSectorExpectedCashSourceRegisterAttestations
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        }

        private async Task<bool> AreExpectedCashSourceMappingsCompleteAsync(
            Guid companyId, Guid budgetVersionId, CancellationToken ct)
        {
            var sources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId).ToListAsync(ct);
            var registered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                if (source.Status != "Approved" || !source.ApprovedBy.HasValue || !source.ApprovedAt.HasValue)
                    return false;

                if (source.SourceKind == "ExternalCashbook")
                {
                    // External cashbooks are identified by their provider-neutral system/ledger/account
                    // tuple, not by an internal UUID. Their documentary authority review is the
                    // completeness evidence; requiring SourceIdentifier here made every valid
                    // external cashbook register impossible to certify.
                    if (string.IsNullOrWhiteSpace(source.ExternalSourceSystemCode) ||
                        !string.Equals(source.ExternalSourceSystemCode,
                            source.ExternalSourceSystemCode.ToUpperInvariant(), StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(source.ExternalLedgerIdentifier) ||
                        string.IsNullOrWhiteSpace(source.ExternalAccountCode) ||
                        !string.Equals(source.SourceCode, source.ExternalAccountCode, StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(source.ExternalCurrency) ||
                        !string.Equals(source.ExternalCurrency, source.ExternalCurrency.ToUpperInvariant(), StringComparison.Ordinal) ||
                        !source.ExternalCreditsIncreaseBalance.HasValue ||
                        string.IsNullOrWhiteSpace(source.SourceOwnerName) ||
                        string.IsNullOrWhiteSpace(source.SourceOwnerRole) ||
                        string.IsNullOrWhiteSpace(source.SourceOwnerWorkContact) ||
                        string.IsNullOrWhiteSpace(source.SourceOwnerAuthorityEvidenceReference) ||
                        source.SourceOwnerAuthorityReviewStatus != "DocumentaryEvidenceReviewed" ||
                        !source.SourceOwnerAuthorityReviewedBy.HasValue ||
                        !source.SourceOwnerAuthorityReviewedAt.HasValue ||
                        source.SourceOwnerAuthorityReviewedBy == source.CreatedBy ||
                        source.SourceOwnerAuthorityReviewedBy == source.SubmittedBy)
                        return false;
                    continue;
                }

                if (!Guid.TryParse(source.SourceIdentifier, out var sourceId)) return false;
                if (source.SourceKind == "ReceivablesControl" || source.SourceKind == "PayablesControl")
                    registered.Add($"{source.SourceKind}:{sourceId:N}");
            }

            // AR/AP control-account mappings are discoverable from company master data.
            // Bank-account and external-source completeness remains a separately evidenced
            // management declaration because ApexERP cannot discover undisclosed external accounts.
            var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var receivableIds = await _db.Customers.Where(x =>
                x.CompanyId == companyId && x.ArAccountId.HasValue)
                .Select(x => x.ArAccountId!.Value).Distinct().ToListAsync(ct);
            foreach (var id in receivableIds) discovered.Add($"ReceivablesControl:{id:N}");

            var payableIds = await _db.Suppliers.Where(x =>
                x.CompanyId == companyId && x.ApAccountId.HasValue)
                .Select(x => x.ApAccountId!.Value).Distinct().ToListAsync(ct);
            foreach (var id in payableIds) discovered.Add($"PayablesControl:{id:N}");

            return registered.SetEquals(discovered);
        }

        public async Task<PublicSectorExpectedCashSourceRegisterAttestation> CreateExpectedCashSourceRegisterAttestationAsync(
            Guid companyId, Guid budgetVersionId, int expectedSourceCount, string entityScope,
            string evidenceReference, Guid actorId, CancellationToken ct = default)
        {
            if (expectedSourceCount <= 0 || string.IsNullOrWhiteSpace(entityScope) ||
                string.IsNullOrWhiteSpace(evidenceReference))
                throw new InvalidOperationException("A positive source count, reporting entity scope and completeness evidence reference are required.");
            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved &&
                x.AccountingBasis == AccountingBasis.Cash, ct)
                ?? throw new InvalidOperationException("An approved cash-basis budget version is required.");
            if (!string.Equals(entityScope.Trim(), version.EntityScope, StringComparison.Ordinal))
                throw new InvalidOperationException("The attested reporting entity scope must exactly match the approved budget version.");
            if (await _db.PublicSectorExpectedCashSourceRegisterAttestations.AnyAsync(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId && x.Status != "Rejected", ct))
                throw new InvalidOperationException("A draft, pending or certified source-register completeness attestation already exists for this budget version. A rejected attestation may be replaced with a new submission.");
            var sources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == budgetVersionId).ToListAsync(ct);
            if (sources.Count != expectedSourceCount || sources.Count == 0 ||
                sources.Any(x => x.Status != "Approved"))
                throw new InvalidOperationException("The declared source count must match a non-empty register containing only approved expected sources.");
            var item = new PublicSectorExpectedCashSourceRegisterAttestation
            {
                CompanyId = companyId, BudgetVersionId = budgetVersionId,
                ExpectedSourceCount = expectedSourceCount, EntityScope = entityScope.Trim(),
                EvidenceReference = evidenceReference.Trim(), Status = "Draft", CreatedBy = actorId
            };
            _db.PublicSectorExpectedCashSourceRegisterAttestations.Add(item);
            _audit.Record(companyId, actorId, "PublicSectorExpectedCashSourceRegisterAttestation.Created",
                "PublicSector", nameof(PublicSectorExpectedCashSourceRegisterAttestation), item.Id, null,
                new { item.BudgetVersionId, item.ExpectedSourceCount, item.EntityScope, item.EvidenceReference });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorExpectedCashSourceRegisterAttestation> SubmitExpectedCashSourceRegisterAttestationAsync(
            Guid companyId, Guid attestationId, Guid actorId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorExpectedCashSourceRegisterAttestations.FirstOrDefaultAsync(x =>
                x.Id == attestationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Source-register completeness attestation not found.");
            if (item.Status != "Draft" || item.CreatedBy != actorId)
                throw new InvalidOperationException("Only the attestation preparer may submit it for independent certification.");
            var sources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == companyId && x.BudgetVersionId == item.BudgetVersionId).ToListAsync(ct);
            if (sources.Count != item.ExpectedSourceCount || sources.Any(x => x.Status != "Approved"))
                throw new InvalidOperationException("The approved source register changed or contains unapproved entries; recreate the attestation.");
            item.Status = "PendingCertification";
            item.SubmittedBy = actorId;
            item.SubmittedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "PublicSectorExpectedCashSourceRegisterAttestation.Submitted",
                "PublicSector", nameof(PublicSectorExpectedCashSourceRegisterAttestation), item.Id,
                new { Status = "Draft" }, new { item.Status, item.SubmittedBy, item.SubmittedAt });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorExpectedCashSourceRegisterAttestation> ReviewExpectedCashSourceRegisterAttestationAsync(
            Guid companyId, Guid attestationId, Guid certifierId, bool accepted,
            string? reviewNote, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                var item = await _db.PublicSectorExpectedCashSourceRegisterAttestations.FirstOrDefaultAsync(x =>
                    x.Id == attestationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Source-register completeness attestation not found.");
                if (item.Status != "PendingCertification")
                    throw new InvalidOperationException("Only a pending source-register completeness attestation can be certified or rejected.");
                if (item.CreatedBy == certifierId || item.SubmittedBy == certifierId)
                    throw new InvalidOperationException("The preparer or submitter cannot certify their own source-register completeness declaration.");
                if (!accepted && string.IsNullOrWhiteSpace(reviewNote))
                    throw new InvalidOperationException("A reason is required when rejecting source-register completeness.");
                var sources = await _db.PublicSectorExpectedCashSources.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == item.BudgetVersionId).ToListAsync(token);
                if (sources.Count != item.ExpectedSourceCount || sources.Count == 0 ||
                    sources.Any(x => x.Status != "Approved"))
                    throw new InvalidOperationException("The expected-source register no longer matches the submitted completeness declaration.");
                if (accepted && !await AreExpectedCashSourceMappingsCompleteAsync(
                    companyId, item.BudgetVersionId, token))
                    throw new InvalidOperationException("The registered AR/AP control accounts do not cover all company-owned customer and supplier subledger mappings.");

                var submissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == item.BudgetVersionId).ToListAsync(token))
                    .GroupBy(x => x.ExpectedCashSourceId)
                    .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First()).ToList();
                var everySourceReconciled = sources.All(source => submissions.Any(submission =>
                    submission.ExpectedCashSourceId == source.Id && submission.Status == "Reviewed" &&
                    submission.RecordLevelStatus == "Reviewed"));
                if (accepted && (!everySourceReconciled || submissions.Count != sources.Count ||
                    submissions.Any(x => x.Status != "Reviewed" || x.RecordLevelStatus != "Reviewed")))
                    throw new InvalidOperationException("Every expected source, including zero-activity sources, must have an independently reviewed source submission and record-level reconciliation before register completeness can be certified.");
                if (accepted)
                {
                    foreach (var submission in submissions)
                    {
                        var expected = sources.Single(x => x.Id == submission.ExpectedCashSourceId);
                        var population = await GetExpectedCashSourcePopulationAsync(companyId, expected,
                            submission.PeriodStart, submission.PeriodEnd, submission.Currency, token);
                        var lines = await _db.PublicSectorCashSourceReconciliationLines.Where(x =>
                            x.CompanyId == companyId && x.CashSourceSubmissionId == submission.Id)
                            .Select(x => x.SourceRecordId).Distinct().ToListAsync(token);
                        if (!population.CurrencyMatches || population.RecordIds.Count != submission.RecordCount ||
                            population.ControlTotal != submission.ControlTotal ||
                            (population.NetMovement.HasValue &&
                                submission.OpeningBalance + population.NetMovement.Value != submission.ClosingBalance) ||
                            !AreCashSourceSubmissionBalancesReconciled(expected,
                                submission.OpeningBalance, submission.ClosingBalance, population) ||
                            !population.RecordIds.SetEquals(lines))
                            throw new InvalidOperationException($"The live source population for {expected.SourceCode} changed or does not match its reviewed control totals and record-level reconciliation.");
                    }
                }
                item.Status = accepted ? "Certified" : "Rejected";
                item.CertifiedBy = certifierId;
                item.CertifiedAt = DateTime.UtcNow;
                item.ReviewNote = string.IsNullOrWhiteSpace(reviewNote) ? null : reviewNote.Trim();
                _audit.Record(companyId, certifierId, "PublicSectorExpectedCashSourceRegisterAttestation.Reviewed",
                    "PublicSector", nameof(PublicSectorExpectedCashSourceRegisterAttestation), item.Id,
                    new { Status = "PendingCertification" },
                    new { item.Status, item.CertifiedBy, item.CertifiedAt, item.ReviewNote });
                await _db.SaveChangesAsync(token);
                return item;
            }, ct);
        }

        public async Task<BudgetComparisonReport> GetBudgetComparisonAsync(Guid companyId, int financialYear,
            CancellationToken ct = default, DateTime? financialStatementPeriodStart = null,
            DateTime? financialStatementPeriodEnd = null, string? financialStatementEntityScope = null)
        {
            if (financialYear < 2000 || financialYear > 2200)
                throw new InvalidOperationException("A valid financial year is required.");
            var original = await _db.PublicSectorBudgetVersions.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Kind == PublicSectorBudgetVersionKind.Original && x.Status == PublicSectorBudgetVersionStatus.Approved)
                .OrderBy(x => x.VersionNumber).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("An approved original budget is required before the IPSAS 24 comparison can be produced.");
            var final = await _db.PublicSectorBudgetVersions.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Kind == PublicSectorBudgetVersionKind.Revised && x.Status == PublicSectorBudgetVersionStatus.Approved)
                .OrderByDescending(x => x.VersionNumber).FirstOrDefaultAsync(ct);
            // Where no revised budget was approved, the final budget is the original budget.
            // A draft/unapproved revision never displaces the last legally approved budget.
            final ??= original;
            var statementPeriodStart = financialStatementPeriodStart ?? original.PeriodStart;
            var statementPeriodEnd = financialStatementPeriodEnd ?? original.PeriodEnd;
            if (statementPeriodStart >= statementPeriodEnd)
                throw new InvalidOperationException("A valid financial-statement reporting period is required.");

            // Company is tenant-filtered by CurrentTenantId. Resolve the selected company explicitly
            // because this service already receives the authenticated CompanyId; PostgreSQL RLS remains active.
            var companyProfile = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                .Select(x => new { x.Name, x.FunctionalCurrency }).FirstOrDefaultAsync(ct);
            var statementEntityScope = string.IsNullOrWhiteSpace(financialStatementEntityScope)
                ? companyProfile?.Name ?? string.Empty : financialStatementEntityScope.Trim();
            var comparabilityIssues = new List<string>();
            if (companyProfile != null && !string.Equals(statementEntityScope, companyProfile.Name, StringComparison.OrdinalIgnoreCase))
                comparabilityIssues.Add("The financial-statement entity scope must match the registered company because no external entity ledger adapter is registered.");
            else if (companyProfile != null)
                statementEntityScope = companyProfile.Name;
            var cashActualsByBudgetLine = new Dictionary<Guid, decimal>();
            var modifiedCashDisclosures = new List<ModifiedCashDisclosureLine>();
            var usesZfrmClassification =
                original.ClassificationBasis.Contains("ZFRM", StringComparison.OrdinalIgnoreCase) ||
                original.ClassificationBasis.Contains("Zimbabwe Financial Reporting Manual", StringComparison.OrdinalIgnoreCase);
            if (usesZfrmClassification)
            {
                var allBudgetLines = original.Lines.Concat(final?.Lines ?? Array.Empty<PublicSectorBudgetVersionLine>()).ToList();
                var accountTypes = await _db.GlAccounts.Where(x =>
                    x.CompanyId == companyId && allBudgetLines.Select(line => line.GlAccountId).Contains(x.Id))
                    .Select(x => new { x.Id, x.Type }).ToDictionaryAsync(x => x.Id, x => x.Type, ct);
                if (allBudgetLines.Any(line => string.IsNullOrWhiteSpace(line.TreasuryClassificationCode) ||
                    !accountTypes.TryGetValue(line.GlAccountId, out var accountType) ||
                    (accountType != GlAccountType.Income && accountType != GlAccountType.Expense)))
                    comparabilityIssues.Add("ZFRM Appendix 5 comparability requires a Treasury category on every budget line and income/expense GL accounts only.");
            }
            if (original.AccountingBasis != AccountingBasis.Accrual &&
                original.AccountingBasis != AccountingBasis.Cash)
                comparabilityIssues.Add("This non-accrual budget basis does not yet have an approved source adapter. Accrual GL actuals cannot be substituted.");

            if (original.AccountingBasis == AccountingBasis.Cash)
            {
                // Cash actuals must come from certified source-linked events attached to the
                // latest approved cash budget version. Never substitute accrual journal totals.
                var actualVersion = final ?? original;
                var cashActuals = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id &&
                    x.EffectiveDate >= actualVersion.PeriodStart && x.EffectiveDate < actualVersion.PeriodEnd)
                    .ToListAsync(ct);
                var reviewedExclusions = await GetReviewedCashSourceExclusionsAsync(
                    companyId, actualVersion.Id, ct);
                if (cashActuals.Count == 0)
                {
                    var zeroAttestation = await _db.PublicSectorCashPeriodAttestations.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id &&
                        x.PeriodStart == actualVersion.PeriodStart && x.PeriodEnd == actualVersion.PeriodEnd &&
                        x.Status == "Certified", ct);
                    var liveCounts = await GetCashPeriodSourceCountsAsync(companyId, actualVersion.PeriodStart,
                        actualVersion.PeriodEnd, ct);
                    var liveSourceCount = liveCounts.Bank + liveCounts.Ar + liveCounts.Ap;
                    var excludedBankCount = reviewedExclusions.Count(x => x.SourceKind == "BankAccount");
                    var excludedArCount = reviewedExclusions.Count(x => x.SourceKind == "ReceivablesControl");
                    var excludedApCount = reviewedExclusions.Count(x => x.SourceKind == "PayablesControl");
                    var allActivityExplicitlyExcluded = liveSourceCount > 0 &&
                        liveCounts.Bank == excludedBankCount && liveCounts.Ar == excludedArCount &&
                        liveCounts.Ap == excludedApCount &&
                        await HasCompleteCashSourceRegisterAsync(companyId, actualVersion.Id, ct);
                    if (liveSourceCount == 0 && zeroAttestation == null)
                        comparabilityIssues.Add("No source-backed cash actuals or independently certified zero-activity attestation are available.");
                    else if (liveSourceCount > 0 && !allActivityExplicitlyExcluded)
                        comparabilityIssues.Add("Cash source activity exists, so a zero-activity attestation is no longer valid; no cash actuals were captured and the complete source population is not covered by independently reviewed exclusions.");
                    else if (zeroAttestation != null && liveSourceCount == 0 &&
                        (zeroAttestation.ObservedBankTransactionCount != 0 ||
                         zeroAttestation.ObservedArReceiptCount != 0 ||
                         zeroAttestation.ObservedApPaymentCount != 0))
                        comparabilityIssues.Add("The zero-activity attestation is no longer valid: its recorded source counts are inconsistent.");
                }

                // Reversal events compensate an existing actual; they are not a second
                // source-population record and must never inflate completeness counts.
                var capturedSourceIds = cashActuals
                    .Where(x => !x.ReversalOfId.HasValue && x.SourceKind == PublicSectorBudgetActualSourceKind.BankTransaction)
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                var arReceiptIds = cashActuals.Where(x => !x.ReversalOfId.HasValue && x.SourceKind == PublicSectorBudgetActualSourceKind.ArReceipt)
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                var apPaymentIds = cashActuals.Where(x => !x.ReversalOfId.HasValue && x.SourceKind == PublicSectorBudgetActualSourceKind.ApPayment)
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                // A source record may instead be explicitly excluded, with a mandatory reason,
                // in the latest record-level reconciliation revision independently reviewed.
                var excludedBankSourceIds = reviewedExclusions.Where(x => x.SourceKind == "BankAccount")
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                var excludedArReceiptIds = reviewedExclusions.Where(x => x.SourceKind == "ReceivablesControl")
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                var excludedApPaymentIds = reviewedExclusions.Where(x => x.SourceKind == "PayablesControl")
                    .Select(x => x.SourceRecordId).Distinct().ToArray();
                var capturedSettlementJournalIds = await _db.ArReceipts
                    .Where(x => x.CompanyId == companyId && arReceiptIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                    .Select(x => x.JournalEntryId!.Value)
                    .Concat(_db.ApPayments.Where(x => x.CompanyId == companyId &&
                        apPaymentIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value))
                    .Distinct().ToArrayAsync(ct);

                // Every posted AR receipt/AP payment in the period must be represented by
                // its own certified source actual, or by a certified bank actual from the
                // same settlement journal. Otherwise a partial source capture could make
                // the period appear complete merely because some cash actuals exist.
                var capturedBankJournalIds = capturedSourceIds.Length == 0
                    ? Array.Empty<Guid>()
                    : await _db.BankTransactions.Where(x => x.CompanyId == companyId &&
                            capturedSourceIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value).Distinct().ToArrayAsync(ct);
                var postedArReceipts = await _db.ArReceipts.Where(x =>
                        x.CompanyId == companyId && x.ReceiptDate >= actualVersion.PeriodStart &&
                        x.ReceiptDate < actualVersion.PeriodEnd && x.JournalEntryId.HasValue &&
                        _db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                            j.CompanyId == companyId && j.Status == JournalStatus.Posted))
                    .Select(x => new { x.Id, JournalEntryId = x.JournalEntryId!.Value }).ToListAsync(ct);
                var postedApPayments = await _db.ApPayments.Where(x =>
                        x.CompanyId == companyId && x.PaymentDate >= actualVersion.PeriodStart &&
                        x.PaymentDate < actualVersion.PeriodEnd && x.JournalEntryId.HasValue &&
                        _db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                            j.CompanyId == companyId && j.Status == JournalStatus.Posted))
                    .Select(x => new { x.Id, JournalEntryId = x.JournalEntryId!.Value }).ToListAsync(ct);
                var missingArSettlementCoverage = postedArReceipts.Count(x =>
                    !arReceiptIds.Contains(x.Id) && !excludedArReceiptIds.Contains(x.Id) &&
                    !capturedBankJournalIds.Contains(x.JournalEntryId));
                var missingApSettlementCoverage = postedApPayments.Count(x =>
                    !apPaymentIds.Contains(x.Id) && !excludedApPaymentIds.Contains(x.Id) &&
                    !capturedBankJournalIds.Contains(x.JournalEntryId));

                // A reconciled bank movement may be represented by its posted AR receipt/AP
                // payment source. Match those settlements through their posted journal identity;
                // do not require duplicate capture of the same underlying cash movement.
                var periodBankMovements = _db.BankTransactions.Where(x => x.CompanyId == companyId &&
                    x.TransactionDate >= actualVersion.PeriodStart && x.TransactionDate < actualVersion.PeriodEnd);
                var uncapturedMovements = await periodBankMovements.CountAsync(x =>
                    !x.IsReconciled || !x.JournalEntryId.HasValue ||
                    !_db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                        j.CompanyId == companyId && j.Status == JournalStatus.Posted) ||
                    (!capturedSourceIds.Contains(x.Id) && !excludedBankSourceIds.Contains(x.Id) &&
                     !capturedSettlementJournalIds.Contains(x.JournalEntryId.Value)), ct);
                var pendingCashActuals = cashActuals.Count(x =>
                    x.Status == PublicSectorBudgetActualStatus.Draft ||
                    x.Status == PublicSectorBudgetActualStatus.PendingCertification);
                var pendingModifiedCashEvents = await _db.ModifiedCashRecognitionLedgerEvents.CountAsync(x =>
                    x.CompanyId == companyId && x.EventDate >= actualVersion.PeriodStart &&
                    x.EventDate < actualVersion.PeriodEnd &&
                    (x.Status == ModifiedCashLedgerEventStatus.Draft ||
                     x.Status == ModifiedCashLedgerEventStatus.PendingCertification), ct);
                if (pendingModifiedCashEvents > 0)
                    comparabilityIssues.Add($"Modified-cash recognition certification is incomplete: {pendingModifiedCashEvents} ledger events remain draft or pending certification.");

                var modifiedCashEvents = await (
                    from ledger in _db.ModifiedCashRecognitionLedgerEvents
                    join policy in _db.ModifiedCashRecognitionPolicies on ledger.PolicyId equals policy.Id
                    join mapping in _db.ModifiedCashRecognitionMappings on
                        new { ledger.PolicyId, ledger.SourceEventKind } equals
                        new { mapping.PolicyId, mapping.SourceEventKind }
                    where ledger.CompanyId == companyId &&
                        ledger.Status == ModifiedCashLedgerEventStatus.Certified &&
                        ledger.EventDate >= actualVersion.PeriodStart &&
                        ledger.EventDate < actualVersion.PeriodEnd &&
                        policy.CompanyId == companyId &&
                        policy.BudgetVersionId == actualVersion.Id &&
                        policy.Status == ModifiedCashRecognitionPolicyStatus.Approved
                    select new { Ledger = ledger, Policy = policy, Mapping = mapping }
                ).ToListAsync(ct);
                var invalidModifiedCashEvents = 0;
                foreach (var captured in modifiedCashEvents)
                {
                    var ledger = captured.Ledger;
                    var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                        x.Id == ledger.CommitmentId && x.CompanyId == companyId, ct);
                    var receipt = await _db.GoodsReceiptLines.Where(x => x.Id == ledger.SourceEventId)
                        .Join(_db.GoodsReceipts.Where(x => x.CompanyId == companyId),
                            line => line.GoodsReceiptId, header => header.Id,
                            (line, header) => new { Line = line, Header = header })
                        .SingleOrDefaultAsync(ct);
                    var mappingValid = commitment != null &&
                        captured.Mapping.CompanyId == companyId &&
                        captured.Mapping.BudgetVersionLineId != Guid.Empty &&
                        await _db.PublicSectorBudgetVersionLines.AnyAsync(x =>
                            x.Id == captured.Mapping.BudgetVersionLineId &&
                            x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id &&
                            x.FundCentreId == commitment!.FundCentreId, ct);
                    var sourceValid = commitment != null && receipt != null &&
                        receipt.Header.PurchaseOrderId == commitment.PurchaseOrderId &&
                        decimal.Round(receipt.Line.QuantityReceived * receipt.Line.UnitCost, 6,
                            MidpointRounding.AwayFromZero) == ledger.Amount &&
                        receipt.Header.ReceiptDate == ledger.EventDate;
                    var policyPeriodValid = ledger.EventDate >= captured.Policy.ReportingPeriodStart &&
                        ledger.EventDate < captured.Policy.ReportingPeriodEnd &&
                        ledger.EventDate >= captured.Policy.EffectiveFrom &&
                        (!captured.Policy.EffectiveTo.HasValue || ledger.EventDate < captured.Policy.EffectiveTo.Value) &&
                        ledger.EvidenceAcceptedAt <= captured.Policy.ReportingPeriodEnd.AddDays(
                            captured.Policy.PostPeriodRecognitionWindowDays);
                    var commitmentNetRecognised = commitment == null ? decimal.MaxValue :
                        await _db.ModifiedCashRecognitionLedgerEvents.Where(x =>
                            x.CompanyId == companyId && x.CommitmentId == commitment.Id &&
                            x.Status == ModifiedCashLedgerEventStatus.Certified)
                            .SumAsync(x => x.EventKind == ModifiedCashLedgerEventKind.Recognition
                                ? x.Amount : -x.Amount, ct);
                    var commitmentBalanceValid = commitment != null &&
                        commitmentNetRecognised >= 0m && commitmentNetRecognised <= commitment.Amount;
                    var valid = false;
                    if (ledger.EventKind == ModifiedCashLedgerEventKind.Recognition)
                        valid = sourceValid && policyPeriodValid && mappingValid && commitmentBalanceValid;
                    else if (ledger.EventKind == ModifiedCashLedgerEventKind.Reversal &&
                        ledger.OriginalEventId.HasValue)
                    {
                        var originalRecognition = await _db.ModifiedCashRecognitionLedgerEvents.FirstOrDefaultAsync(x =>
                            x.Id == ledger.OriginalEventId.Value && x.CompanyId == companyId &&
                            x.Status == ModifiedCashLedgerEventStatus.Certified &&
                            x.EventKind == ModifiedCashLedgerEventKind.Recognition &&
                            !x.OriginalEventId.HasValue, ct);
                        var postedInvoiceExists = commitment != null && await _db.ApInvoices.AnyAsync(x =>
                            x.CompanyId == companyId && x.CommitmentId == commitment.Id &&
                            (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Paid ||
                             x.Status == InvoiceStatus.Partial), ct);
                        valid = sourceValid && policyPeriodValid && mappingValid &&
                            originalRecognition != null && commitment != null && !postedInvoiceExists && commitmentBalanceValid &&
                            !await _db.ModifiedCashRecognitionLedgerEvents.AnyAsync(x =>
                                x.CompanyId == companyId && x.OriginalEventId == originalRecognition.Id &&
                                x.EventKind == ModifiedCashLedgerEventKind.Liquidation &&
                                x.Status != ModifiedCashLedgerEventStatus.Rejected, ct) &&
                            originalRecognition.PolicyId == ledger.PolicyId &&
                            originalRecognition.CommitmentId == ledger.CommitmentId &&
                            originalRecognition.SourceEventId == ledger.SourceEventId &&
                            originalRecognition.Amount == ledger.Amount && originalRecognition.EventDate == ledger.EventDate;
                    }
                    else if (ledger.EventKind == ModifiedCashLedgerEventKind.Liquidation &&
                        ledger.OriginalEventId.HasValue)
                    {
                        var originalRecognition = await _db.ModifiedCashRecognitionLedgerEvents.FirstOrDefaultAsync(x =>
                            x.Id == ledger.OriginalEventId.Value && x.CompanyId == companyId &&
                            x.Status == ModifiedCashLedgerEventStatus.Certified &&
                            x.EventKind == ModifiedCashLedgerEventKind.Recognition &&
                            !x.OriginalEventId.HasValue, ct);
                        var settlement = await ModifiedCashApSettlementEvidenceValidator.ValidateAsync(
                            _db, companyId, ledger.SourceEventId, ledger.CommitmentId, ct);
                        valid = policyPeriodValid && mappingValid && commitmentBalanceValid && originalRecognition != null &&
                            settlement != null && originalRecognition.PolicyId == ledger.PolicyId &&
                            originalRecognition.CommitmentId == ledger.CommitmentId &&
                            originalRecognition.SourceEventKind == ledger.SourceEventKind &&
                            settlement.AllocatedAmount == ledger.Amount &&
                            settlement.PaymentDate == ledger.EventDate &&
                            !await _db.ModifiedCashRecognitionLedgerEvents.AnyAsync(x =>
                                x.CompanyId == companyId && x.OriginalEventId == originalRecognition.Id &&
                                x.EventKind == ModifiedCashLedgerEventKind.Reversal &&
                                x.Status != ModifiedCashLedgerEventStatus.Rejected, ct);
                    }
                    if (!valid)
                        invalidModifiedCashEvents++;
                    else if (captured.Policy.Treatment == ModifiedCashBudgetTreatment.DiscloseSeparately)
                    {
                        var budgetLineDescription = await _db.PublicSectorBudgetVersionLines.Where(x =>
                            x.Id == captured.Mapping.BudgetVersionLineId && x.CompanyId == companyId)
                            .Select(x => x.Description).SingleOrDefaultAsync(ct) ?? string.Empty;
                        modifiedCashDisclosures.Add(new ModifiedCashDisclosureLine(
                            captured.Policy.Id, captured.Policy.PolicyReference, ledger.EventKind.ToString(),
                            ledger.EventDate,
                            ledger.EventKind == ModifiedCashLedgerEventKind.Recognition ? ledger.Amount : -ledger.Amount,
                            actualVersion.Currency, captured.Mapping.BudgetVersionLineId,
                            budgetLineDescription, ledger.EvidenceReference));
                    }
                }
                if (invalidModifiedCashEvents > 0)
                    comparabilityIssues.Add($"Modified-cash recognition evidence is stale or invalid for {invalidModifiedCashEvents} certified ledger events.");

                var certifiedActuals = cashActuals.Where(x =>
                    x.Status == PublicSectorBudgetActualStatus.Certified ||
                    x.Status == PublicSectorBudgetActualStatus.Reversed).ToList();
                var invalidCertifiedCashActuals = 0;
                foreach (var certifiedActual in certifiedActuals)
                {
                    if (certifiedActual.ReversalOfId.HasValue)
                    {
                        var reversalTarget = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                            x.Id == certifiedActual.ReversalOfId.Value && x.CompanyId == companyId, ct);
                        if (reversalTarget == null || reversalTarget.Status != PublicSectorBudgetActualStatus.Reversed ||
                            reversalTarget.Amount != certifiedActual.Amount || reversalTarget.EventKind == certifiedActual.EventKind ||
                            string.IsNullOrWhiteSpace(certifiedActual.ReversalReason))
                        {
                            invalidCertifiedCashActuals++;
                        }
                        else if (certifiedActual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                        {
                            if (!certifiedActual.ReversalSourceRecordId.HasValue)
                                invalidCertifiedCashActuals++;
                            else
                            {
                                try
                                {
                                    await ValidateExternalCashbookBudgetActualReversalAsync(
                                        companyId, reversalTarget, certifiedActual, ct);
                                    if (!await IsCertifiedCashActualSourceValidAsync(companyId, certifiedActual, ct))
                                        invalidCertifiedCashActuals++;
                                }
                                catch (InvalidOperationException)
                                {
                                    invalidCertifiedCashActuals++;
                                }
                            }
                        }
                    }
                    else if (!await IsCertifiedCashActualSourceValidAsync(companyId, certifiedActual, ct))
                        invalidCertifiedCashActuals++;
                }

                if (uncapturedMovements > 0)
                    comparabilityIssues.Add($"Cash actual source coverage is incomplete: {uncapturedMovements} posted bank movements are unreconciled or have not been captured.");
                if (missingArSettlementCoverage > 0)
                    comparabilityIssues.Add($"Cash actual source coverage is incomplete: {missingArSettlementCoverage} posted AR receipts are neither captured directly nor covered by a captured bank settlement.");
                if (missingApSettlementCoverage > 0)
                    comparabilityIssues.Add($"Cash actual source coverage is incomplete: {missingApSettlementCoverage} posted AP payments are neither captured directly nor covered by a captured bank settlement.");
                if (pendingCashActuals > 0)
                    comparabilityIssues.Add($"Cash actual certification is incomplete: {pendingCashActuals} actual records remain draft or pending certification.");
                if (invalidCertifiedCashActuals > 0)
                    comparabilityIssues.Add($"Cash actual evidence has changed or is no longer valid for {invalidCertifiedCashActuals} certified or reversed records.");

                // A source-backed comparison is not complete merely because captured actuals
                // agree with posted settlements. Require a complete approved source register,
                // independently reviewed control totals and independently reviewed record-level
                // allocations/exclusions for every registered source (including zero-record sources).
                var expectedSources = await _db.PublicSectorExpectedCashSources.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id).ToListAsync(ct);
                var sourceSubmissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id).ToListAsync(ct))
                    .GroupBy(x => x.ExpectedCashSourceId)
                    .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First()).ToList();
                var sourceRegisterApproved = expectedSources.Count > 0 &&
                    expectedSources.All(x => x.Status == "Approved");
                var everyExpectedSourceReviewed = expectedSources.All(source =>
                    sourceSubmissions.Any(submission => submission.ExpectedCashSourceId == source.Id &&
                        submission.Status == "Reviewed" && submission.RecordLevelStatus == "Reviewed"));
                var noOrphanOrUnreviewedSubmissions = sourceSubmissions.Count == expectedSources.Count &&
                    sourceSubmissions.All(submission => submission.Status == "Reviewed" &&
                        submission.RecordLevelStatus == "Reviewed" &&
                        expectedSources.Any(source => source.Id == submission.ExpectedCashSourceId));
                var liveSourcePopulationsComplete = sourceRegisterApproved && noOrphanOrUnreviewedSubmissions;
                if (liveSourcePopulationsComplete)
                {
                    foreach (var expected in expectedSources)
                    {
                        var submission = sourceSubmissions.Single(x => x.ExpectedCashSourceId == expected.Id);
                        try
                        {
                            var population = await GetExpectedCashSourcePopulationAsync(companyId, expected,
                                submission.PeriodStart, submission.PeriodEnd, submission.Currency, ct);
                            if (!population.CurrencyMatches || population.RecordIds.Count != submission.RecordCount ||
                                population.ControlTotal != submission.ControlTotal ||
                                (population.NetMovement.HasValue &&
                                    submission.OpeningBalance + population.NetMovement.Value != submission.ClosingBalance) ||
                                !await IsCurrentCashSourceReconciliationAsync(companyId, expected, submission, population, ct))
                            {
                                liveSourcePopulationsComplete = false;
                                break;
                            }
                        }
                        catch (InvalidOperationException)
                        {
                            // A changed or incomplete live source population blocks comparability;
                            // report generation must return a non-comparable result rather than
                            // throwing an API error or presenting stale certified actuals.
                            liveSourcePopulationsComplete = false;
                            break;
                        }
                    }
                }
                var registerAttestation = await _db.PublicSectorExpectedCashSourceRegisterAttestations
                    .Where(x => x.CompanyId == companyId && x.BudgetVersionId == actualVersion.Id)
                    .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
                var sourceMappingsComplete = await AreExpectedCashSourceMappingsCompleteAsync(
                    companyId, actualVersion.Id, ct);
                var registerCompletenessCertified = registerAttestation != null &&
                    registerAttestation.Status == "Certified" &&
                    registerAttestation.CertifiedBy.HasValue && registerAttestation.CertifiedAt.HasValue &&
                    registerAttestation.ExpectedSourceCount == expectedSources.Count &&
                    registerAttestation.EntityScope == actualVersion.EntityScope &&
                    sourceRegisterApproved && everyExpectedSourceReviewed &&
                    noOrphanOrUnreviewedSubmissions && sourceMappingsComplete;
                if (!sourceRegisterApproved)
                    comparabilityIssues.Add("The approved expected cash-source register is missing or contains unapproved entries.");
                if (!everyExpectedSourceReviewed || !noOrphanOrUnreviewedSubmissions)
                    comparabilityIssues.Add("One or more expected cash sources lack independently reviewed source control totals or record-level reconciliation.");
                if (!sourceMappingsComplete)
                    comparabilityIssues.Add("The expected-source register omits an AR/AP control-account mapping discovered from company master data.");
                if (!registerCompletenessCertified)
                    comparabilityIssues.Add("Independent expected-source register completeness certification is missing, stale or inconsistent with the approved budget scope.");

                var liveSourceRegisterComplete = await HasCompleteCashSourceRegisterAsync(
                    companyId, actualVersion.Id, ct);
                var cashSourceControlsComplete = sourceRegisterApproved && everyExpectedSourceReviewed &&
                    noOrphanOrUnreviewedSubmissions && liveSourcePopulationsComplete &&
                    sourceMappingsComplete && registerCompletenessCertified && liveSourceRegisterComplete;
                if (!liveSourcePopulationsComplete || !liveSourceRegisterComplete)
                    comparabilityIssues.Add("The live source record population, control total, currency or independent certification no longer agrees with the reviewed source reconciliation.");
                if (uncapturedMovements == 0 && missingArSettlementCoverage == 0 &&
                    missingApSettlementCoverage == 0 && pendingCashActuals == 0 &&
                    invalidCertifiedCashActuals == 0 && cashSourceControlsComplete)
                {
                    foreach (var group in cashActuals
                        .Where(x => x.Status == PublicSectorBudgetActualStatus.Certified ||
                            x.Status == PublicSectorBudgetActualStatus.Reversed)
                        .GroupBy(x => x.BudgetVersionLineId))
                        cashActualsByBudgetLine[group.Key] = group.Sum(x =>
                            x.ReversalOfId.HasValue ? -x.Amount : x.Amount);
                    foreach (var group in modifiedCashEvents
                        .Where(x => x.Policy.Treatment == ModifiedCashBudgetTreatment.IncludeInBudgetActual)
                        .GroupBy(x => x.Mapping.BudgetVersionLineId))
                    {
                        var modifiedCashAmount = group.Sum(x =>
                            x.Ledger.EventKind == ModifiedCashLedgerEventKind.Recognition
                                ? x.Ledger.Amount : -x.Ledger.Amount);
                        cashActualsByBudgetLine[group.Key] =
                            (cashActualsByBudgetLine.TryGetValue(group.Key, out var capturedAmount)
                                ? capturedAmount : 0m) + modifiedCashAmount;
                    }
                }
            }
            if (companyProfile == null)
                comparabilityIssues.Add("The registered company profile could not be resolved.");
            else
            {
                // Budget EntityScope may describe a subset of the registered entity. The approved
                // Fund Centre/Cost Centre dimensions define that subset and are reconciled to the
                // full registered financial-statement entity below.
                if (!string.Equals(original.Currency, companyProfile.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
                    comparabilityIssues.Add("The budget currency does not match the company's functional currency.");
            }
            if (final != null)
            {
                if (final.AccountingBasis != original.AccountingBasis)
                    comparabilityIssues.Add("Original and final budgets use different accounting bases.");
                if (final.PeriodStart != original.PeriodStart || final.PeriodEnd != original.PeriodEnd)
                    comparabilityIssues.Add("Original and final budgets cover different reporting periods.");
                if (final.Currency != original.Currency)
                    comparabilityIssues.Add("Original and final budgets use different currencies.");
                if (final.ClassificationBasis != original.ClassificationBasis)
                    comparabilityIssues.Add("Original and final budgets use different classification bases.");
                if (final.EntityScope != original.EntityScope)
                    comparabilityIssues.Add("Original and final budgets use different entity scopes.");
            }
            if (original.AccountingBasis == AccountingBasis.Accrual)
            {
                // Do not silently omit posted actuals whose fund-centre/cost-centre dimensions
                // cannot be matched to an approved budget line. Such rows would otherwise
                // disappear from the IPSAS 24 comparison while the report appeared comparable.
                var budgetScopeLines = original.Lines.Concat(final!.Lines).ToList();
                // The statutory actual population is the whole company's posted income/expense
                // ledger, not merely accounts already present in the budget. Otherwise an
                // unbudgeted account or dimension disappears while the report still claims
                // comparable actuals.
                var postedBudgetScopeActuals = await (
                    from line in _db.JournalLines.AsNoTracking()
                    join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where journal.CompanyId == companyId && account.CompanyId == companyId &&
                        (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense) &&
                        journal.EntryDate >= original.PeriodStart && journal.EntryDate < original.PeriodEnd &&
                        journal.Source != JournalSource.YearEnd &&
                        (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                    select new { line.GlAccountId, line.FundCentreId, line.CostCentreId }
                ).ToListAsync(ct);
                var unmappedBudgetScopeActuals = postedBudgetScopeActuals.Count(actual =>
                    !actual.FundCentreId.HasValue ||
                    (actual.CostCentreId.HasValue && !_db.CostCentres.Any(cost =>
                        cost.Id == actual.CostCentreId.Value && cost.CompanyId == companyId)) ||
                    !budgetScopeLines.Any(budgetLine =>
                        budgetLine.GlAccountId == actual.GlAccountId &&
                        budgetLine.FundCentreId == actual.FundCentreId.Value &&
                        budgetLine.CostCentreId == actual.CostCentreId));
                if (unmappedBudgetScopeActuals > 0)
                    comparabilityIssues.Add($"Posted actuals have missing or unmatched Fund Centre/cost-centre dimensions; accrual actual coverage is incomplete: {unmappedBudgetScopeActuals} posted income/expense GL lines are outside the approved budget dimensions or have missing Fund Centre/cost-centre mappings.");
            }
            if (original.AccountingBasis == AccountingBasis.Cash && final != null)
            {
                var omittedOriginalDimensions = original.Lines.Count(originalLine =>
                    !final.Lines.Any(finalLine =>
                        finalLine.FundCentreId == originalLine.FundCentreId &&
                        finalLine.GlAccountId == originalLine.GlAccountId &&
                        finalLine.CostCentreId == originalLine.CostCentreId &&
                        string.Equals(finalLine.ClassificationCode, originalLine.ClassificationCode,
                            StringComparison.OrdinalIgnoreCase)));
                if (omittedOriginalDimensions > 0)
                    comparabilityIssues.Add($"The final cash budget omits {omittedOriginalDimensions} original budget dimensions. Retain zero-value lines for removed classifications so execution actuals can still be captured and compared without misreporting them as zero.");
            }

            var comparable = comparabilityIssues.Count == 0;
            var comparabilityMessage = comparable
                ? original.AccountingBasis == AccountingBasis.Cash
                    ? "Cash-basis actuals are sourced from certified bank transactions, AR receipts and AP payments mapped to approved budget lines; independently reviewed exclusions account for out-of-budget source records. Source register completeness, live record populations, control totals, entity, currency, classification and reporting-period checks passed. Complete the separate Statement of Cash Flows reconciliation before statutory issue."
                    : "Accrual-basis ledger actuals are comparable because the budget basis, registered entity, functional currency, classification basis and reporting period agree."
                : string.Join(" ", comparabilityIssues);
            var rows = new List<BudgetComparisonLine>();
            var dimensions = original.Lines.Concat(final?.Lines ?? Array.Empty<PublicSectorBudgetVersionLine>())
                .GroupBy(x => $"{x.FundCentreId:N}|{x.GlAccountId:N}|{x.CostCentreId?.ToString("N") ?? "none"}|{x.ClassificationCode}")
                .Select(g => new
                {
                    OriginalLine = g.FirstOrDefault(x => original.Lines.Any(o => o.Id == x.Id)),
                    FinalLine = final?.Lines.FirstOrDefault(x => x.FundCentreId == g.First().FundCentreId &&
                        x.GlAccountId == g.First().GlAccountId && x.CostCentreId == g.First().CostCentreId &&
                        x.ClassificationCode == g.First().ClassificationCode)
                }).ToList();
            var costCentreIds = dimensions.Select(x => (x.FinalLine ?? x.OriginalLine!).CostCentreId)
                .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
            var costCentres = await _db.CostCentres.Where(x =>
                x.CompanyId == companyId && costCentreIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            foreach (var dimension in dimensions)
            {
                var line = dimension.OriginalLine ?? dimension.FinalLine!;
                var account = await _db.GlAccounts.FirstAsync(x => x.Id == line.GlAccountId && x.CompanyId == companyId, ct);
                var fund = await _db.FundCentres.FirstAsync(x => x.Id == line.FundCentreId && x.CompanyId == companyId, ct);
                var costCentre = line.CostCentreId.HasValue && costCentres.TryGetValue(line.CostCentreId.Value, out var foundCostCentre)
                    ? foundCostCentre : null;
                decimal? actual = null;
                if (comparable)
                {
                    if (original.AccountingBasis == AccountingBasis.Cash)
                    {
                        var actualLine = dimension.FinalLine ?? dimension.OriginalLine!;
                        actual = cashActualsByBudgetLine.TryGetValue(actualLine.Id, out var cashAmount)
                            ? cashAmount : 0m;
                    }
                    else
                    {
                        var raw = await _db.JournalLines.Where(l => l.GlAccountId == line.GlAccountId &&
                            l.FundCentreId == line.FundCentreId && l.CostCentreId == line.CostCentreId &&
                            l.JournalEntry!.CompanyId == companyId &&
                            l.JournalEntry.EntryDate >= original.PeriodStart && l.JournalEntry.EntryDate < original.PeriodEnd &&
                            l.JournalEntry.Source != JournalSource.YearEnd &&
                            (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
                            .SumAsync(l => account.Type == GlAccountType.Income ? l.BaseCredit - l.BaseDebit : l.BaseDebit - l.BaseCredit, ct);
                        actual = raw;
                    }
                }
                var originalAmount = dimension.OriginalLine?.Amount ?? 0m;
                var amendmentExplanation = final?.Kind != PublicSectorBudgetVersionKind.Revised
                    ? null
                    : final.AmendmentNature switch
                    {
                        PublicSectorBudgetAmendmentNature.ReallocationWithinBudget =>
                            $"Reallocation within the approved budget: {final.AmendmentReason}",
                        PublicSectorBudgetAmendmentNature.OtherAuthorisedFactors =>
                            $"Other authorised factors: {final.AmendmentReason}",
                        PublicSectorBudgetAmendmentNature.Mixed =>
                            $"Reallocation and other authorised factors: {final.AmendmentReason}",
                        _ => $"Amendment nature not recorded. {final.AmendmentReason}"
                    };
                // A dimension absent from the final approved budget has a final amount of zero,
                // not an unknown/null amount. The same applies to a line introduced after the
                // original budget: its original amount is zero.
                var finalAmount = dimension.FinalLine?.Amount ?? 0m;
                var variance = actual.HasValue ? finalAmount - actual.Value : (decimal?)null;
                rows.Add(new BudgetComparisonLine(dimension.OriginalLine?.LineNumber ?? dimension.FinalLine!.LineNumber,
                    line.Description, fund.Code, fund.Name, fund.Level.ToString(),
                    costCentre?.Code ?? string.Empty, costCentre?.Name ?? string.Empty,
                    account.Code, account.Name, account.Type.ToString(), line.ClassificationCode,
                    dimension.FinalLine != null ? dimension.FinalLine.TreasuryClassificationCode : dimension.OriginalLine?.TreasuryClassificationCode,
                    dimension.FinalLine != null ? dimension.FinalLine.NoteReference : dimension.OriginalLine?.NoteReference,
                    originalAmount, finalAmount, actual, variance,
                    actual.HasValue && finalAmount != 0m
                        ? Math.Round(variance!.Value / finalAmount * 100m, 2) : null,
                    dimension.OriginalLine == null
                        ? $"Line introduced in the final approved budget. {amendmentExplanation}"
                        : dimension.FinalLine == null
                            ? $"Line removed from the final approved budget. {amendmentExplanation}"
                            : amendmentExplanation,
                    (dimension.FinalLine ?? dimension.OriginalLine!).Id));
            }

            var reconciliations = await _db.PublicSectorBudgetReconciliations
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == final!.Id &&
                    x.StatementPeriodStart == statementPeriodStart && x.StatementPeriodEnd == statementPeriodEnd &&
                    x.StatementEntityScope == statementEntityScope &&
                    x.Status == PublicSectorBudgetReconciliationStatus.Approved)
                .OrderBy(x => x.Type).ThenBy(x => x.StatementSection).ThenBy(x => x.Description).ToListAsync(ct);
            var varianceExplanations = await _db.PublicSectorBudgetVarianceExplanations
                .Where(x => x.CompanyId == companyId && x.BudgetVersionId == final!.Id)
                .OrderBy(x => x.CreatedAt).ToListAsync(ct);
            var explanationComplete = comparable && rows.Where(x =>
                x.ActualOnComparableBasis.HasValue && x.Variance.HasValue && x.Variance.Value != 0m)
                .All(line => varianceExplanations.Any(explanation =>
                    explanation.BudgetVersionLineId == line.BudgetVersionLineId &&
                    explanation.Status == "Approved" && explanation.VarianceAmount == line.Variance!.Value));
            var originalToFinalExplanationsComplete = final!.Kind != PublicSectorBudgetVersionKind.Revised ||
                (final.AmendmentNature.HasValue && !string.IsNullOrWhiteSpace(final.AmendmentReason));

            var comparableRevenueActual = comparable
                ? rows.Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.ActualOnComparableBasis ?? 0m)
                : (decimal?)null;
            var comparableExpenseActual = comparable
                ? rows.Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.ActualOnComparableBasis ?? 0m)
                : (decimal?)null;

            var automaticReconciliationCandidates = new List<BudgetAutomaticReconciliationCandidate>();
            decimal statementRevenueActual = 0m;
            decimal statementExpenseActual = 0m;
            if (comparable && comparableRevenueActual.HasValue && comparableExpenseActual.HasValue)
            {
                var accountTypes = await _db.GlAccounts.Where(x => x.CompanyId == companyId &&
                    (x.Type == GlAccountType.Income || x.Type == GlAccountType.Expense))
                    .ToDictionaryAsync(x => x.Id, x => x.Type, ct);
                var accountIds = accountTypes.Keys.ToArray();
                var queryStart = statementPeriodStart < original.PeriodStart ? statementPeriodStart : original.PeriodStart;
                var queryEnd = statementPeriodEnd > original.PeriodEnd ? statementPeriodEnd : original.PeriodEnd;
                var rawGlRows = await _db.JournalLines.Where(x => accountIds.Contains(x.GlAccountId) &&
                    x.JournalEntry!.CompanyId == companyId &&
                    x.JournalEntry.EntryDate >= queryStart && x.JournalEntry.EntryDate < queryEnd &&
                    x.JournalEntry.Source != JournalSource.YearEnd &&
                    (x.JournalEntry.Status == JournalStatus.Posted || x.JournalEntry.Status == JournalStatus.Reversed))
                    .Select(x => new
                    {
                        x.Id, x.GlAccountId, x.FundCentreId, x.CostCentreId,
                        x.BaseDebit, x.BaseCredit, EntryDate = x.JournalEntry!.EntryDate
                    }).ToListAsync(ct);
                var glRows = rawGlRows.Select(x => (x.Id, x.GlAccountId, x.FundCentreId, x.CostCentreId,
                    x.BaseDebit, x.BaseCredit, x.EntryDate, AccountType: accountTypes[x.GlAccountId])).ToList();
                var cashActualFingerprintRows = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == final.Id &&
                    x.EffectiveDate >= original.PeriodStart && x.EffectiveDate < original.PeriodEnd)
                    .Select(x => new
                    {
                        x.Id, x.BudgetVersionLineId, x.SourceKind, x.SourceRecordId, x.SourceReference,
                        x.SourceDate, x.SourceAmount, x.Amount, x.ExchangeRateToBudgetCurrency,
                        x.Status, x.ReversalOfId, x.CertifiedBy, x.CertifiedAt
                    }).ToListAsync(ct);
                // Original and final approved dimensions both belong to the budget comparison.
                // A dimension removed from the final budget remains in the comparable subset.
                var comparisonBudgetLines = original.Lines.Concat(final!.Lines).ToList();
                var budgetScopeKeys = comparisonBudgetLines.Select(x => (x.FundCentreId, x.CostCentreId)).ToHashSet();
                var budgetLineKeys = comparisonBudgetLines.Select(x => (x.FundCentreId, x.GlAccountId, x.CostCentreId)).ToHashSet();
                var budgetPeriodRows = glRows.Where(x => x.EntryDate >= original.PeriodStart && x.EntryDate < original.PeriodEnd).ToList();
                var statementPeriodRows = glRows.Where(x => x.EntryDate >= statementPeriodStart && x.EntryDate < statementPeriodEnd).ToList();
                var budgetedRows = budgetPeriodRows.Where(x => x.FundCentreId.HasValue &&
                    budgetLineKeys.Contains((x.FundCentreId.Value, x.GlAccountId, x.CostCentreId))).ToList();
                var budgetScopeRows = budgetPeriodRows.Where(x => x.FundCentreId.HasValue &&
                    budgetScopeKeys.Contains((x.FundCentreId.Value, x.CostCentreId))).ToList();

                decimal Revenue(IEnumerable<(Guid Id, Guid GlAccountId, Guid? FundCentreId, Guid? CostCentreId,
                    decimal BaseDebit, decimal BaseCredit, DateTime EntryDate, GlAccountType AccountType)> source) =>
                    source.Where(x => x.AccountType == GlAccountType.Income).Sum(x => x.BaseCredit - x.BaseDebit);
                decimal Expense(IEnumerable<(Guid Id, Guid GlAccountId, Guid? FundCentreId, Guid? CostCentreId,
                    decimal BaseDebit, decimal BaseCredit, DateTime EntryDate, GlAccountType AccountType)> source) =>
                    source.Where(x => x.AccountType == GlAccountType.Expense).Sum(x => x.BaseDebit - x.BaseCredit);

                var budgetedRevenue = Revenue(budgetedRows);
                var budgetedExpense = Expense(budgetedRows);
                var budgetScopeRevenue = Revenue(budgetScopeRows);
                var budgetScopeExpense = Expense(budgetScopeRows);
                var budgetPeriodRevenue = Revenue(budgetPeriodRows);
                var budgetPeriodExpense = Expense(budgetPeriodRows);
                statementRevenueActual = Revenue(statementPeriodRows);
                statementExpenseActual = Expense(statementPeriodRows);

                var basisRevenue = budgetedRevenue - comparableRevenueActual.Value;
                var basisExpense = budgetedExpense - comparableExpenseActual.Value;
                var presentationRevenue = budgetScopeRevenue - budgetedRevenue;
                var presentationExpense = budgetScopeExpense - budgetedExpense;
                var entityRevenue = budgetPeriodRevenue - budgetScopeRevenue;
                var entityExpense = budgetPeriodExpense - budgetScopeExpense;
                var timingRevenue = statementRevenueActual - budgetPeriodRevenue;
                var timingExpense = statementExpenseActual - budgetPeriodExpense;

                var fingerprintMaterial = new StringBuilder()
                    .Append(final.Id.ToString("N")).Append('|')
                    .Append(original.PeriodStart.ToString("O")).Append('|').Append(original.PeriodEnd.ToString("O")).Append('|')
                    .Append(statementPeriodStart.ToString("O")).Append('|').Append(statementPeriodEnd.ToString("O")).Append('|')
                    .Append(statementEntityScope).Append('|')
                    .AppendJoin(';', final.Lines.OrderBy(x => x.Id).Select(x =>
                        $"{x.Id:N}:{x.FundCentreId:N}:{x.GlAccountId:N}:{x.CostCentreId?.ToString("N") ?? "none"}:{x.Amount}")).Append('|')
                    .AppendJoin(';', glRows.OrderBy(x => x.Id).Select(x =>
                        $"{x.Id:N}:{x.GlAccountId:N}:{x.AccountType}:{x.FundCentreId?.ToString("N") ?? "none"}:{x.CostCentreId?.ToString("N") ?? "none"}:{x.EntryDate:O}:{x.BaseDebit}:{x.BaseCredit}")).Append('|')
                    .AppendJoin(';', cashActualsByBudgetLine.OrderBy(x => x.Key).Select(x => $"{x.Key:N}:{x.Value}")).Append('|')
                    .AppendJoin(';', cashActualFingerprintRows.OrderBy(x => x.Id).Select(x =>
                        $"{x.Id:N}:{x.BudgetVersionLineId:N}:{x.SourceKind}:{x.SourceRecordId:N}:{x.SourceReference}:{x.SourceDate:O}:{x.SourceAmount}:{x.Amount}:{x.ExchangeRateToBudgetCurrency}:{x.Status}:{x.ReversalOfId?.ToString("N") ?? "none"}:{x.CertifiedBy?.ToString("N") ?? "none"}:{x.CertifiedAt:O}"))
                    .ToString();
                var sourceFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintMaterial)));
                var calculatedAt = DateTime.UtcNow;
                foreach (var section in new[]
                {
                    (Name: "Revenue", Basis: basisRevenue, Timing: timingRevenue, Entity: entityRevenue, Presentation: presentationRevenue),
                    (Name: "Expense", Basis: basisExpense, Timing: timingExpense, Entity: entityExpense, Presentation: presentationExpense)
                })
                {
                    automaticReconciliationCandidates.Add(new BudgetAutomaticReconciliationCandidate(
                        PublicSectorBudgetReconciliationType.Basis, section.Name, section.Basis,
                        "Accrual financial-statement actuals for budgeted dimensions less comparable budget actuals.", sourceFingerprint, calculatedAt));
                    automaticReconciliationCandidates.Add(new BudgetAutomaticReconciliationCandidate(
                        PublicSectorBudgetReconciliationType.Timing, section.Name, section.Timing,
                        "Financial-statement period actuals less actuals for the approved budget period.", sourceFingerprint, calculatedAt));
                    automaticReconciliationCandidates.Add(new BudgetAutomaticReconciliationCandidate(
                        PublicSectorBudgetReconciliationType.Entity, section.Name, section.Entity,
                        "Full registered-entity actuals for the budget period less actuals within the approved budget Fund Centre/Cost Centre scope.", sourceFingerprint, calculatedAt));
                    automaticReconciliationCandidates.Add(new BudgetAutomaticReconciliationCandidate(
                        PublicSectorBudgetReconciliationType.Presentation, section.Name, section.Presentation,
                        "Actuals within the approved budget scope but on GL accounts not presented as budget lines.", sourceFingerprint, calculatedAt));
                }

                var reconstructedRevenue = comparableRevenueActual.Value + basisRevenue + presentationRevenue + entityRevenue + timingRevenue;
                var reconstructedExpense = comparableExpenseActual.Value + basisExpense + presentationExpense + entityExpense + timingExpense;
                if (Math.Abs(reconstructedRevenue - statementRevenueActual) > 0.01m ||
                    Math.Abs(reconstructedExpense - statementExpenseActual) > 0.01m)
                {
                    comparabilityIssues.Add("The automated basis, timing, entity and presentation reconciliation does not arithmetically reproduce the registered financial-statement totals.");
                    comparable = false;
                    comparabilityMessage = string.Join(" ", comparabilityIssues);
                    automaticReconciliationCandidates.Clear();
                }
            }

            bool CategoryCovered(PublicSectorBudgetReconciliationType type, string section)
            {
                var candidate = automaticReconciliationCandidates.SingleOrDefault(x =>
                    x.Type == type && string.Equals(x.StatementSection, section, StringComparison.OrdinalIgnoreCase));
                if (candidate == null) return false;
                var rowsForCategory = reconciliations.Where(x => x.Type == type &&
                    string.Equals(x.StatementSection, section, StringComparison.OrdinalIgnoreCase) &&
                    x.SourceFingerprint == candidate.SourceFingerprint).ToList();
                var noDifferenceRows = rowsForCategory.Where(x => x.IsNoDifferenceAttestation).ToList();
                var adjustmentRows = rowsForCategory.Where(x => !x.IsNoDifferenceAttestation).ToList();
                if (candidate.ExpectedAdjustment == 0m)
                    return noDifferenceRows.Count == 1 && adjustmentRows.Count == 0 &&
                        noDifferenceRows[0].SourceFingerprint == candidate.SourceFingerprint;
                if (noDifferenceRows.Count != 0 || adjustmentRows.Count == 0 ||
                    adjustmentRows.Any(x => x.SourceFingerprint != candidate.SourceFingerprint))
                    return false;
                return section == "Revenue"
                    ? adjustmentRows.All(x => x.ExpenseAmount == 0m && x.OperatingAmount == 0m &&
                        x.InvestingAmount == 0m && x.FinancingAmount == 0m) &&
                        adjustmentRows.Sum(x => x.RevenueAmount) == candidate.ExpectedAdjustment
                    : adjustmentRows.All(x => x.RevenueAmount == 0m && x.OperatingAmount == 0m &&
                        x.InvestingAmount == 0m && x.FinancingAmount == 0m) &&
                        adjustmentRows.Sum(x => x.ExpenseAmount) == candidate.ExpectedAdjustment;
            }

            var reconciliationTypes = new[]
            {
                PublicSectorBudgetReconciliationType.Basis,
                PublicSectorBudgetReconciliationType.Timing,
                PublicSectorBudgetReconciliationType.Entity,
                PublicSectorBudgetReconciliationType.Presentation
            };
            var revenueCovered = automaticReconciliationCandidates.Count == 8 &&
                reconciliationTypes.All(type => CategoryCovered(type, "Revenue"));
            var expenseCovered = automaticReconciliationCandidates.Count == 8 &&
                reconciliationTypes.All(type => CategoryCovered(type, "Expense"));
            var revenueAdjustment = automaticReconciliationCandidates
                .Where(x => x.StatementSection == "Revenue").Sum(x => x.ExpectedAdjustment);
            var expenseAdjustment = automaticReconciliationCandidates
                .Where(x => x.StatementSection == "Expense").Sum(x => x.ExpectedAdjustment);
            var scopeDifference = !string.Equals(original.EntityScope, statementEntityScope, StringComparison.OrdinalIgnoreCase);
            var periodDifference = statementPeriodStart != original.PeriodStart || statementPeriodEnd != original.PeriodEnd;
            var financialStatementReconciliationRequired = original.AccountingBasis == AccountingBasis.Cash ||
                scopeDifference || periodDifference || automaticReconciliationCandidates.Any(x => x.ExpectedAdjustment != 0m);
            var financialStatementReconciliationComplete = comparable &&
                (!financialStatementReconciliationRequired || (revenueCovered && expenseCovered));
            var financialStatementReconciliationMessage = !comparable
                ? "Comparable budget actuals or source evidence are incomplete, so automated financial-statement reconciliation cannot be completed."
                : !financialStatementReconciliationRequired
                    ? "Budget and financial statements use the same accrual basis, entity scope and reporting period; automated basis, timing, entity and presentation differences are zero."
                    : financialStatementReconciliationComplete
                        ? "Basis, timing, entity/scope and presentation adjustments for both revenue and expense match the current system calculation and have independent approval."
                        : $"Independent approval is still required for: {string.Join(", ", automaticReconciliationCandidates.Where(x => !CategoryCovered(x.Type, x.StatementSection)).Select(x => $"{x.Type}/{x.StatementSection}"))}.";
            var financialStatementReconciliation = new BudgetFinancialStatementReconciliation(
                financialStatementReconciliationRequired, financialStatementReconciliationComplete,
                financialStatementReconciliationMessage, comparableRevenueActual, revenueAdjustment,
                financialStatementReconciliationComplete && comparableRevenueActual.HasValue
                    ? comparableRevenueActual.Value + revenueAdjustment : null,
                revenueCovered, comparableExpenseActual, expenseAdjustment,
                financialStatementReconciliationComplete && comparableExpenseActual.HasValue
                    ? comparableExpenseActual.Value + expenseAdjustment : null,
                expenseCovered);

            return new BudgetComparisonReport(original.Id, final.Id, financialYear, original.Currency,
                original.AccountingBasis.ToString(), original.ClassificationBasis, original.EntityScope,
                statementEntityScope, original.PeriodStart, original.PeriodEnd,
                statementPeriodStart, statementPeriodEnd, true, comparable,
                comparabilityMessage, rows, reconciliations, automaticReconciliationCandidates,
                varianceExplanations, explanationComplete,
                originalToFinalExplanationsComplete, financialStatementReconciliation)
            {
                ModifiedCashDisclosures = modifiedCashDisclosures
            };
        }


        private async Task<BudgetComparisonLine> GetCurrentBudgetVarianceLineAsync(
            Guid companyId, Guid budgetVersionId, Guid budgetVersionLineId, CancellationToken ct)
        {
            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved, ct)
                ?? throw new InvalidOperationException("An approved final budget version is required.");
            var report = await GetBudgetComparisonAsync(companyId, version.FinancialYear, ct);
            if (report.FinalBudgetVersionId != budgetVersionId || !report.ComparableActualsAvailable)
                throw new InvalidOperationException("Variance explanations require the current approved final budget and comparable actuals.");
            return report.Lines.FirstOrDefault(x => x.BudgetVersionLineId == budgetVersionLineId)
                ?? throw new InvalidOperationException("The budget line is not part of the current final budget comparison.");
        }

        public async Task<PublicSectorBudgetVarianceExplanation> CreateBudgetVarianceExplanationAsync(
            Guid companyId, Guid budgetVersionId, Guid budgetVersionLineId,
            string explanation, string evidenceReference, Guid actorId, CancellationToken ct = default,
            string? commentReference = null)
        {
            if (string.IsNullOrWhiteSpace(explanation) || string.IsNullOrWhiteSpace(evidenceReference))
                throw new InvalidOperationException("A variance explanation and supporting evidence reference are required.");
            var line = await GetCurrentBudgetVarianceLineAsync(companyId, budgetVersionId, budgetVersionLineId, ct);
            if (!line.Variance.HasValue || line.Variance.Value == 0m)
                throw new InvalidOperationException("A variance explanation is only required for a non-zero final-budget-to-actual variance.");
            if (await _db.PublicSectorBudgetVarianceExplanations.AnyAsync(x =>
                x.CompanyId == companyId && x.BudgetVersionLineId == budgetVersionLineId &&
                x.VarianceAmount == line.Variance.Value && x.Status != "Rejected", ct))
                throw new InvalidOperationException("An active explanation already exists for this exact variance. If the actual amount has changed, a new explanation may be prepared while the prior approved explanation remains immutable audit history.");
            var item = new PublicSectorBudgetVarianceExplanation
            {
                CompanyId = companyId, BudgetVersionId = budgetVersionId,
                BudgetVersionLineId = budgetVersionLineId, VarianceAmount = line.Variance.Value,
                Explanation = explanation.Trim(), EvidenceReference = evidenceReference.Trim(),
                CommentReference = string.IsNullOrWhiteSpace(commentReference)
                    ? evidenceReference.Trim() : commentReference.Trim(),
                Status = "Draft", CreatedBy = actorId
            };
            _db.PublicSectorBudgetVarianceExplanations.Add(item);
            _audit.Record(companyId, actorId, "PublicSectorBudgetVarianceExplanation.Created", "PublicSector",
                nameof(PublicSectorBudgetVarianceExplanation), item.Id, null,
                new { item.BudgetVersionId, item.BudgetVersionLineId, item.VarianceAmount,
                    item.Explanation, item.EvidenceReference, item.CommentReference });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorBudgetVarianceExplanation> SubmitBudgetVarianceExplanationAsync(
            Guid companyId, Guid explanationId, Guid actorId, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorBudgetVarianceExplanations.FirstOrDefaultAsync(x =>
                x.Id == explanationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Budget variance explanation not found.");
            if (item.Status != "Draft" || item.CreatedBy != actorId)
                throw new InvalidOperationException("Only the preparer may submit a draft variance explanation.");
            var current = await GetCurrentBudgetVarianceLineAsync(companyId, item.BudgetVersionId, item.BudgetVersionLineId, ct);
            if (current.Variance != item.VarianceAmount)
                throw new InvalidOperationException("The actual variance has changed since the explanation was prepared. Recreate the explanation against the current comparison.");
            item.Status = "PendingReview";
            item.SubmittedBy = actorId;
            item.SubmittedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "PublicSectorBudgetVarianceExplanation.Submitted", "PublicSector",
                nameof(PublicSectorBudgetVarianceExplanation), item.Id, new { Status = "Draft" },
                new { item.Status, item.SubmittedBy, item.SubmittedAt });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public async Task<PublicSectorBudgetVarianceExplanation> ReviewBudgetVarianceExplanationAsync(
            Guid companyId, Guid explanationId, Guid reviewerId, bool accepted,
            string? reviewNote, CancellationToken ct = default)
        {
            var item = await _db.PublicSectorBudgetVarianceExplanations.FirstOrDefaultAsync(x =>
                x.Id == explanationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Budget variance explanation not found.");
            if (item.Status != "PendingReview" || item.CreatedBy == reviewerId || item.SubmittedBy == reviewerId)
                throw new InvalidOperationException("A pending variance explanation requires an independent reviewer.");
            if (!accepted && string.IsNullOrWhiteSpace(reviewNote))
                throw new InvalidOperationException("A reason is required when rejecting a variance explanation.");
            if (accepted)
            {
                var current = await GetCurrentBudgetVarianceLineAsync(companyId, item.BudgetVersionId, item.BudgetVersionLineId, ct);
                if (current.Variance != item.VarianceAmount)
                    throw new InvalidOperationException("The actual variance changed after submission. Reject and recreate the explanation against the current comparison.");
            }
            item.Status = accepted ? "Approved" : "Rejected";
            item.ReviewedBy = reviewerId;
            item.ReviewedAt = DateTime.UtcNow;
            item.ReviewNote = string.IsNullOrWhiteSpace(reviewNote) ? null : reviewNote.Trim();
            _audit.Record(companyId, reviewerId, "PublicSectorBudgetVarianceExplanation.Reviewed", "PublicSector",
                nameof(PublicSectorBudgetVarianceExplanation), item.Id, new { Status = "PendingReview" },
                new { item.Status, item.ReviewedBy, item.ReviewedAt, item.ReviewNote });
            await _db.SaveChangesAsync(ct);
            return item;
        }

        public Task<PublicSectorBudgetAllocation> CreateBudgetAllocationAsync(Guid companyId, Guid fundCentreId,
            Guid glAccountId, Guid? costCentreId, int financialYear, decimal amount, Guid actorId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateBudgetAllocationCoreAsync(companyId, fundCentreId, glAccountId,
                    costCentreId, financialYear, amount, actorId, token);
            }, ct);
        }

        private async Task<PublicSectorBudgetAllocation> CreateBudgetAllocationCoreAsync(Guid companyId, Guid fundCentreId,
            Guid glAccountId, Guid? costCentreId, int financialYear, decimal amount, Guid actorId, CancellationToken ct = default)
        {
            if (amount <= 0 || financialYear < 2000 || financialYear > 2200)
                throw new InvalidOperationException("A positive allocation amount and valid financial year are required.");

            var fundCentre = await _db.FundCentres.FirstOrDefaultAsync(x =>
                x.Id == fundCentreId && x.CompanyId == companyId && x.FinancialYear == financialYear, ct)
                ?? throw new InvalidOperationException("Fund centre was not found for the selected company and financial year.");
            if (fundCentre.IsClosed) throw new InvalidOperationException("A closed fund centre cannot receive budget allocations.");

            var account = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                x.Id == glAccountId && x.CompanyId == companyId && x.IsActive && x.Type == GlAccountType.Expense, ct)
                ?? throw new InvalidOperationException("Budget allocations must reference an active expense account in this company.");
            if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                x.Id == costCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))
                throw new InvalidOperationException("Cost centre was not found or is inactive in this company.");

            if (await _db.PublicSectorBudgetAllocations.AnyAsync(x =>
                x.CompanyId == companyId && x.FundCentreId == fundCentreId && x.GlAccountId == glAccountId &&
                x.CostCentreId == costCentreId && x.FinancialYear == financialYear, ct))
                throw new InvalidOperationException("A budget allocation already exists for this fund centre, account, cost centre and financial year.");

            var allocation = new PublicSectorBudgetAllocation
            {
                CompanyId = companyId, FundCentreId = fundCentreId, GlAccountId = account.Id,
                CostCentreId = costCentreId, FinancialYear = financialYear, Amount = amount,
                Status = PublicSectorBudgetAllocationStatus.Draft, CreatedBy = actorId
            };
            _db.PublicSectorBudgetAllocations.Add(allocation);
            _audit.Record(companyId, actorId, "PublicSectorBudgetAllocation.Created", "PublicSector",
                nameof(PublicSectorBudgetAllocation), allocation.Id, null,
                new { allocation.FundCentreId, allocation.GlAccountId, allocation.CostCentreId,
                    allocation.FinancialYear, allocation.Amount, allocation.Status });
            await _db.SaveChangesAsync(ct);
            return allocation;
        }

        public async Task MarkBudgetAllocationPendingAsync(Guid companyId, Guid allocationId, Guid workflowId, CancellationToken ct = default)
        {
            var allocation = await _db.PublicSectorBudgetAllocations.FirstOrDefaultAsync(x =>
                x.Id == allocationId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Budget allocation not found.");
            if (allocation.Status != PublicSectorBudgetAllocationStatus.Draft)
                throw new InvalidOperationException("Only a draft budget allocation can be submitted for approval.");
            var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x =>
                x.Id == workflowId && x.CompanyId == companyId && x.RequestType == "PublicSectorBudgetAllocation" &&
                x.ReferenceId == allocation.Id && x.Amount == allocation.Amount &&
                x.FundCentreId == allocation.FundCentreId && x.Status == WorkflowStatus.Pending, ct)
                ?? throw new InvalidOperationException("A matching pending approval workflow is required.");
            allocation.ApprovalWorkflowId = workflow.Id;
            allocation.Status = PublicSectorBudgetAllocationStatus.PendingApproval;
            await _db.SaveChangesAsync(ct);
        }

        public async Task<PublicSectorBudgetAllocation> FinaliseBudgetAllocationApprovalAsync(Guid companyId,
            Guid allocationId, Guid actorId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                var allocation = await _db.PublicSectorBudgetAllocations.FirstOrDefaultAsync(x =>
                    x.Id == allocationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Budget allocation not found.");
                if (allocation.Status != PublicSectorBudgetAllocationStatus.PendingApproval || !allocation.ApprovalWorkflowId.HasValue)
                    throw new InvalidOperationException("Only a pending allocation with an approval workflow can be approved.");
                var workflow = await _db.WorkflowRequests.Include(x => x.Approvals).FirstOrDefaultAsync(x =>
                    x.Id == allocation.ApprovalWorkflowId.Value && x.CompanyId == companyId &&
                    x.RequestType == "PublicSectorBudgetAllocation" && x.ReferenceId == allocation.Id &&
                    x.Status == WorkflowStatus.Approved && x.Approvals.Any(a => a.Approved && a.ApproverId == actorId), token)
                    ?? throw new InvalidOperationException("The independent approval workflow has not been approved.");
                if (workflow.SubmittedBy == actorId)
                    throw new InvalidOperationException("The allocation submitter cannot finalise their own approval.");
                await _db.AcquireTransactionLockAsync($"public-sector-budget-allocation:{companyId:N}:{allocation.FundCentreId:N}", token);
                var fundCentre = await _db.FundCentres.FirstOrDefaultAsync(x =>
                    x.Id == allocation.FundCentreId && x.CompanyId == companyId && !x.IsClosed, token)
                    ?? throw new InvalidOperationException("The allocation's fund centre is closed or unavailable.");
                var approvedTotal = await _db.PublicSectorBudgetAllocations
                    .Where(x => x.CompanyId == companyId && x.FundCentreId == allocation.FundCentreId &&
                        x.FinancialYear == allocation.FinancialYear && x.Status == PublicSectorBudgetAllocationStatus.Approved &&
                        x.Id != allocation.Id)
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (approvedTotal + allocation.Amount > fundCentre.AppropriationAmount + fundCentre.CarriedForwardAmount)
                    throw new InvalidOperationException("Approved allocations cannot exceed the fund centre's appropriation plus carried-forward balance.");
                var beforeApproval = new { allocation.Status, allocation.ApprovedBy, allocation.ApprovedAt };
                allocation.Status = PublicSectorBudgetAllocationStatus.Approved;
                allocation.ApprovedBy = actorId;
                allocation.ApprovedAt = DateTime.UtcNow;
                _audit.Record(companyId, actorId, "PublicSectorBudgetAllocation.Approved", "PublicSector",
                    nameof(PublicSectorBudgetAllocation), allocation.Id, beforeApproval,
                    new { allocation.Status, allocation.ApprovedBy, allocation.ApprovedAt,
                        allocation.ApprovalWorkflowId, allocation.Amount });
                await _db.SaveChangesAsync(token);
                return allocation;
            }, ct);
        }

        public async Task<List<PublicSectorBudgetVarianceLine>> GetBudgetVarianceReportAsync(Guid companyId,
            int financialYear, Guid? fundCentreId = null, CancellationToken ct = default)
        {
            if (financialYear < 2000 || financialYear > 2200)
                throw new InvalidOperationException("A valid financial year is required.");

            if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(x =>
                    x.Id == fundCentreId.Value && x.CompanyId == companyId, ct))
                throw new InvalidOperationException("Fund centre not found in the authenticated company.");

            var allocations = await _db.PublicSectorBudgetAllocations.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.FinancialYear == financialYear &&
                    x.Status == PublicSectorBudgetAllocationStatus.Approved &&
                    (!fundCentreId.HasValue || x.FundCentreId == fundCentreId.Value))
                .GroupBy(x => new { x.FundCentreId, x.GlAccountId, x.CostCentreId })
                .Select(group => new
                {
                    group.Key.FundCentreId, group.Key.GlAccountId, group.Key.CostCentreId,
                    Budget = group.Sum(x => x.Amount)
                }).ToListAsync(ct);

            var fiscalStartMonth = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                .Select(x => x.FiscalYearStartMonth).SingleOrDefaultAsync(ct);
            if (fiscalStartMonth == 0)
                throw new InvalidOperationException("The authenticated company was not found or its fiscal-year start month is not configured.");
            if (fiscalStartMonth is < 1 or > 12)
                throw new InvalidOperationException("The company fiscal-year start month must be configured from 1 to 12.");
            var periodStart = FiscalCalendar.FiscalYearStart(new DateTime(financialYear, 12, 31), fiscalStartMonth);
            var periodEnd = periodStart.AddYears(1);
            var invalidActualAttribution = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId && line.FundCentreId.HasValue &&
                    (!fundCentreId.HasValue || line.FundCentreId == fundCentreId.Value) &&
                    journal.EntryDate >= periodStart && journal.EntryDate < periodEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    (!_db.FundCentres.Any(fund => fund.Id == line.FundCentreId.Value &&
                        fund.CompanyId == companyId) ||
                     !_db.GlAccounts.Any(account => account.Id == line.GlAccountId &&
                        account.CompanyId == companyId) ||
                     (line.CostCentreId.HasValue && !_db.CostCentres.Any(cost =>
                        cost.Id == line.CostCentreId.Value && cost.CompanyId == companyId)))
                select line.Id).AnyAsync(ct);
            if (invalidActualAttribution)
                throw new InvalidOperationException("Posted fund-centre actuals contain a fund-centre or GL account reference outside the selected company.");

            // Aggregate posted accrual actuals independently of approved budget rows. This keeps
            // actual-only dimensions visible instead of silently dropping overspend with no budget.
            var actuals = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                join fund in _db.FundCentres.AsNoTracking() on line.FundCentreId equals fund.Id
                join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                where journal.CompanyId == companyId && fund.CompanyId == companyId &&
                    account.CompanyId == companyId && line.FundCentreId.HasValue &&
                    (!line.CostCentreId.HasValue ||
                     _db.CostCentres.Any(cost => cost.Id == line.CostCentreId.Value && cost.CompanyId == companyId)) &&
                    (!fundCentreId.HasValue || line.FundCentreId == fundCentreId.Value) &&
                    journal.EntryDate >= periodStart && journal.EntryDate < periodEnd &&
                    journal.Source != JournalSource.YearEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                group line by new { FundCentreId = line.FundCentreId!.Value,
                    line.GlAccountId, line.CostCentreId } into grouped
                select new
                {
                    grouped.Key.FundCentreId, grouped.Key.GlAccountId, grouped.Key.CostCentreId,
                    Actual = grouped.Sum(x => x.BaseDebit - x.BaseCredit)
                }).ToListAsync(ct);

            var keys = allocations.Select(x => (x.FundCentreId, x.GlAccountId, x.CostCentreId))
                .Union(actuals.Select(x => (x.FundCentreId, x.GlAccountId, x.CostCentreId)))
                .Distinct().ToList();
            if (keys.Count == 0) return new List<PublicSectorBudgetVarianceLine>();

            var fundIds = keys.Select(x => x.FundCentreId).Distinct().ToList();
            var accountIds = keys.Select(x => x.GlAccountId).Distinct().ToList();
            var costCentreIds = keys.Where(x => x.CostCentreId.HasValue)
                .Select(x => x.CostCentreId!.Value).Distinct().ToList();
            var funds = await _db.FundCentres.AsNoTracking()
                .Where(x => x.CompanyId == companyId && fundIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var accounts = await _db.GlAccounts.AsNoTracking()
                .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var costCentres = costCentreIds.Count == 0
                ? new Dictionary<Guid, CostCentre>()
                : await _db.CostCentres.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && costCentreIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            if (funds.Count != fundIds.Count || accounts.Count != accountIds.Count ||
                costCentres.Count != costCentreIds.Count)
                throw new InvalidOperationException("Approved public-sector budget dimensions must resolve to fund centres, GL accounts and cost centres owned by the selected company.");
            var budgetByKey = allocations.ToDictionary(x =>
                (x.FundCentreId, x.GlAccountId, x.CostCentreId), x => x.Budget);
            var actualByKey = actuals.ToDictionary(x =>
                (x.FundCentreId, x.GlAccountId, x.CostCentreId), x => x.Actual);

            var result = new List<PublicSectorBudgetVarianceLine>(keys.Count);
            foreach (var key in keys)
            {
                if (!funds.TryGetValue(key.FundCentreId, out var fund) ||
                    !accounts.TryGetValue(key.GlAccountId, out var account))
                    continue;
                var costCentre = key.CostCentreId.HasValue &&
                    costCentres.TryGetValue(key.CostCentreId.Value, out var resolvedCostCentre)
                    ? resolvedCostCentre : null;
                var budget = budgetByKey.GetValueOrDefault(key);
                var actual = actualByKey.GetValueOrDefault(key);
                var variance = budget - actual;
                result.Add(new PublicSectorBudgetVarianceLine(fund.Id, fund.Code, fund.Name,
                    financialYear, account.Id, account.Code, account.Name,
                    key.CostCentreId, costCentre?.Code, costCentre?.Name,
                    budget, actual, variance,
                    budget == 0m ? 0m : Math.Round(variance / budget * 100m, 2))
                { HasApprovedBudget = budgetByKey.ContainsKey(key) });
            }
            return result.OrderBy(x => x.FundCentreCode).ThenBy(x => x.AccountCode)
                .ThenBy(x => x.CostCentreCode).ToList();
        }

        public sealed record PublicSectorClassificationLine(
            string ProgrammeCode, string ProgrammeName, string EconomicClassificationCode,
            string EconomicClassificationName, string? ObjectiveCode, string? ObjectiveName,
            decimal ApprovedBudget, decimal PostedActuals, decimal Variance, decimal VariancePercent);

        /// <summary>
        /// Government expenditure schedule across the dimensions already maintained by the ledger:
        /// fund-centre hierarchy (programme), GL account SubType (economic classification), and
        /// cost centre (administrative/objective dimension). Classification codes are tenant-defined;
        /// no national statutory code set is assumed or fabricated.
        /// </summary>
        public async Task<List<PublicSectorClassificationLine>> GetClassificationScheduleAsync(
            Guid companyId, int financialYear, Guid? fundCentreId = null, CancellationToken ct = default)
        {
            if (financialYear < 2000 || financialYear > 2200)
                throw new InvalidOperationException("A valid financial year is required.");
            if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(x =>
                    x.Id == fundCentreId.Value && x.CompanyId == companyId, ct))
                throw new InvalidOperationException("Fund centre not found in the authenticated company.");

            var approved = await _db.PublicSectorBudgetAllocations.AsNoTracking()
                .Where(a => a.CompanyId == companyId && a.FinancialYear == financialYear &&
                    a.Status == PublicSectorBudgetAllocationStatus.Approved &&
                    (!fundCentreId.HasValue || a.FundCentreId == fundCentreId.Value))
                .GroupBy(a => new { a.FundCentreId, a.GlAccountId, a.CostCentreId })
                .Select(group => new
                {
                    group.Key.FundCentreId, group.Key.GlAccountId, group.Key.CostCentreId,
                    Budget = group.Sum(x => x.Amount)
                }).ToListAsync(ct);

            var fiscalStartMonth = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                .Select(x => x.FiscalYearStartMonth).SingleOrDefaultAsync(ct);
            if (fiscalStartMonth == 0)
                throw new InvalidOperationException("The authenticated company was not found or its fiscal-year start month is not configured.");
            if (fiscalStartMonth is < 1 or > 12)
                throw new InvalidOperationException("The company fiscal-year start month must be configured from 1 to 12.");
            var periodStart = FiscalCalendar.FiscalYearStart(new DateTime(financialYear, 12, 31), fiscalStartMonth);
            var periodEnd = periodStart.AddYears(1);
            var invalidActualAttribution = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId && line.FundCentreId.HasValue &&
                    (!fundCentreId.HasValue || line.FundCentreId == fundCentreId.Value) &&
                    journal.EntryDate >= periodStart && journal.EntryDate < periodEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    (!_db.FundCentres.Any(fund => fund.Id == line.FundCentreId.Value &&
                        fund.CompanyId == companyId) ||
                     !_db.GlAccounts.Any(account => account.Id == line.GlAccountId &&
                        account.CompanyId == companyId))
                select line.Id).AnyAsync(ct);
            if (invalidActualAttribution)
                throw new InvalidOperationException("Posted fund-centre actuals contain a fund-centre or GL account reference outside the selected company.");

            var actuals = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                join fund in _db.FundCentres.AsNoTracking() on line.FundCentreId equals fund.Id
                join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                where journal.CompanyId == companyId && fund.CompanyId == companyId &&
                    account.CompanyId == companyId && line.FundCentreId.HasValue &&
                    (!fundCentreId.HasValue || line.FundCentreId == fundCentreId.Value) &&
                    journal.EntryDate >= periodStart && journal.EntryDate < periodEnd &&
                    journal.Source != JournalSource.YearEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                group line by new { FundCentreId = line.FundCentreId!.Value,
                    line.GlAccountId, line.CostCentreId } into grouped
                select new
                {
                    grouped.Key.FundCentreId, grouped.Key.GlAccountId, grouped.Key.CostCentreId,
                    Actual = grouped.Sum(x => x.BaseDebit - x.BaseCredit)
                }).ToListAsync(ct);

            var keys = approved.Select(x => (x.FundCentreId, x.GlAccountId, x.CostCentreId))
                .Union(actuals.Select(x => (x.FundCentreId, x.GlAccountId, x.CostCentreId)))
                .Distinct().ToList();
            var fundIds = keys.Select(x => x.FundCentreId).Distinct().ToList();
            var accountIds = keys.Select(x => x.GlAccountId).Distinct().ToList();
            var costCentreIds = keys.Where(x => x.CostCentreId.HasValue)
                .Select(x => x.CostCentreId!.Value).Distinct().ToList();
            var funds = await _db.FundCentres.AsNoTracking()
                .Where(x => x.CompanyId == companyId && fundIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var accounts = await _db.GlAccounts.AsNoTracking()
                .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var costCentres = costCentreIds.Count == 0
                ? new Dictionary<Guid, CostCentre>()
                : await _db.CostCentres.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && costCentreIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            if (funds.Count != fundIds.Count || accounts.Count != accountIds.Count ||
                costCentres.Count != costCentreIds.Count)
                throw new InvalidOperationException("Approved public-sector classification dimensions must resolve to fund centres, GL accounts and cost centres owned by the selected company.");
            var budgetByKey = approved.ToDictionary(x =>
                (x.FundCentreId, x.GlAccountId, x.CostCentreId), x => x.Budget);
            var actualByKey = actuals.ToDictionary(x =>
                (x.FundCentreId, x.GlAccountId, x.CostCentreId), x => x.Actual);

            var lines = new List<PublicSectorClassificationLine>(keys.Count);
            foreach (var key in keys)
            {
                if (!funds.TryGetValue(key.FundCentreId, out var fund) ||
                    !accounts.TryGetValue(key.GlAccountId, out var account))
                    continue;
                var costCentre = key.CostCentreId.HasValue &&
                    costCentres.TryGetValue(key.CostCentreId.Value, out var resolvedCostCentre)
                    ? resolvedCostCentre : null;
                var code = string.IsNullOrWhiteSpace(account.SubType) ? "UNCLASSIFIED" : account.SubType.Trim();
                var budget = budgetByKey.GetValueOrDefault(key);
                var actual = actualByKey.GetValueOrDefault(key);
                var variance = budget - actual;
                lines.Add(new PublicSectorClassificationLine(
                    fund.Code, fund.Name, code, code, costCentre?.Code, costCentre?.Name,
                    budget, actual, variance,
                    budget == 0m ? 0m : Math.Round(variance / budget * 100m, 2)));
            }

            return lines.OrderBy(x => x.ProgrammeCode)
                .ThenBy(x => x.EconomicClassificationCode).ThenBy(x => x.ObjectiveCode)
                .ToList();
        }

        public Task<FundCentre> CreateFundCentreAsync(Guid companyId, string code, string name, FundCentreLevel level,
            Guid? parentId, int financialYear, decimal appropriationAmount, decimal carriedForward, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateFundCentreCoreAsync(companyId, code, name, level, parentId,
                    financialYear, appropriationAmount, carriedForward, token);
            }, ct);
        }

        private async Task<FundCentre> CreateFundCentreCoreAsync(Guid companyId, string code, string name, FundCentreLevel level,
            Guid? parentId, int financialYear, decimal appropriationAmount, decimal carriedForward, CancellationToken ct = default)
        {
            if (parentId.HasValue)
            {
                var parent = await _db.FundCentres.FirstOrDefaultAsync(f => f.Id == parentId && f.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("Parent fund centre not found.");
                if (level != (FundCentreLevel)((int)parent.Level + 1)) throw new InvalidOperationException("A child fund centre must be exactly one level below its parent (Vote > Program > Sub-Program).");
                if (parent.FinancialYear != financialYear) throw new InvalidOperationException("A child fund centre must belong to the same financial year as its parent.");
            }

            else if (level != FundCentreLevel.Vote)
                throw new InvalidOperationException("A root fund centre must be a Vote.");
            if (financialYear < 2000 || financialYear > 2200 || appropriationAmount < 0 || carriedForward < 0)
                throw new InvalidOperationException("Financial year and appropriation amounts are invalid.");

            var fc = new FundCentre
            {
                CompanyId = companyId,
                Code = code,
                Name = name,
                Level = level,
                ParentId = parentId,
                FinancialYear = financialYear,
                AppropriationAmount = appropriationAmount,
                CarriedForwardAmount = carriedForward
            };
            _db.FundCentres.Add(fc);
            await _db.SaveChangesAsync(ct);
            return fc;
        }

        public async Task<IReadOnlyList<CommitmentLedgerEntry>> GetCommitmentLedgerAsync(
            Guid companyId, Guid commitmentId, CancellationToken ct = default, int page = 1, int pageSize = 100)
        {
            if (page < 1) throw new InvalidOperationException("Ledger page must be at least 1.");
            if (pageSize < 1 || pageSize > 500)
                throw new InvalidOperationException("Ledger page size must be between 1 and 500.");
            int skip;
            try { skip = checked((page - 1) * pageSize); }
            catch (OverflowException) { throw new InvalidOperationException("Ledger page is outside the supported range."); }

            var exists = await _db.Commitments.AnyAsync(x => x.CompanyId == companyId && x.Id == commitmentId, ct);
            if (!exists) throw new InvalidOperationException("Commitment not found in this company.");
            return await _db.CommitmentLedgerEntries.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.CommitmentId == commitmentId)
                .OrderByDescending(x => x.Sequence)
                .Skip(skip).Take(pageSize)
                .ToListAsync(ct);
        }

        private async Task AppendCommitmentLedgerEntryAsync(Commitment commitment, string eventType,
            decimal amountDelta, decimal realisedAmountDelta, decimal outstandingAmount,
            string reason, string sourceReference, Guid actorId, CancellationToken ct)
        {
            var sequence = (await _db.CommitmentLedgerEntries
                .Where(x => x.CompanyId == commitment.CompanyId && x.CommitmentId == commitment.Id)
                .Select(x => (long?)x.Sequence).MaxAsync(ct) ?? 0L) + 1L;
            _db.CommitmentLedgerEntries.Add(new CommitmentLedgerEntry
            {
                CompanyId = commitment.CompanyId,
                CommitmentId = commitment.Id,
                Sequence = sequence,
                EventType = eventType,
                AmountDelta = amountDelta,
                RealisedAmountDelta = realisedAmountDelta,
                OutstandingAmount = outstandingAmount,
                Reason = reason,
                SourceReference = sourceReference,
                ActorId = actorId,
                OccurredAtUtc = DateTime.UtcNow
            });
        }

        private async Task EnsureCommitmentOpeningBalanceAsync(
            Commitment commitment, Guid actorId, CancellationToken ct)
        {
            if (await _db.CommitmentLedgerEntries.AnyAsync(x =>
                x.CompanyId == commitment.CompanyId && x.CommitmentId == commitment.Id, ct))
                return;

            var outstanding = commitment.Status == CommitmentStatus.Active
                ? commitment.Amount - commitment.RealisedAmount : 0m;
            await AppendCommitmentLedgerEntryAsync(commitment, "OpeningBalance",
                commitment.Amount, commitment.RealisedAmount, outstanding,
                "Legacy commitment opening balance captured before the first controlled movement.",
                $"LEGACY-COMMITMENT:{commitment.Id:D}", actorId, ct);
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>Creates an encumbrance against a fund centre when a PO is approved. Blocks the
        /// commitment (unless overridden) if it would exceed available budget.</summary>
        public async Task<Commitment> CommitAsync(Guid companyId, Guid fundCentreId, Guid purchaseOrderId, decimal amount,
            bool allowOverride, string? overrideReason, Guid actorId, string? ipAddress = null, CancellationToken ct = default)
        {
            if (amount <= 0) throw new InvalidOperationException("A commitment amount must be greater than zero.");
            if (allowOverride && string.IsNullOrWhiteSpace(overrideReason))
                throw new InvalidOperationException("A budget override requires a recorded justification.");

            return await _db.InTransactionAsync(async token =>
            {
                // Company currency configuration must not change while a functional-currency
                // commitment is being measured and added to the encumbrance ledger.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{fundCentreId:N}", token);
                // Serialise commitment creation with PO cancellation and commitment adjustments.
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{purchaseOrderId:N}", token);
                var fundCentre = await _db.FundCentres.FirstOrDefaultAsync(f => f.Id == fundCentreId && f.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Fund centre not found.");
                if (fundCentre.IsClosed) throw new InvalidOperationException("A closed fund centre cannot accept new commitments.");

                var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == purchaseOrderId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Purchase order not found in this company.");
                if (purchaseOrder.Status != PurchaseOrderStatus.Approved || purchaseOrder.FundCentreId != fundCentreId)
                    throw new InvalidOperationException("A commitment requires an approved purchase order assigned to the same fund centre.");
                var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == companyId && x.TenantId == _db.CurrentTenantId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var functionalCurrency = company.FunctionalCurrency?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(functionalCurrency) ||
                    JournalValidator.NormaliseCurrency(functionalCurrency) is null)
                    throw new InvalidOperationException("The company's functional currency is not configured for public-sector commitments.");
                if (string.IsNullOrWhiteSpace(purchaseOrder.Currency) ||
                    !string.Equals(purchaseOrder.Currency.Trim(), functionalCurrency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        "The commitment ledger is denominated in company functional currency. The purchase order must have that currency until an approved PO-to-functional-currency FX snapshot and provenance are implemented.");
                if (purchaseOrder.Total != amount)
                    throw new InvalidOperationException("The commitment amount must equal the approved purchase order total.");
                if (allowOverride)
                {
                    var overrideApproval = await _db.WorkflowRequests.Include(w => w.Approvals)
                        .FirstOrDefaultAsync(w => w.CompanyId == companyId &&
                            w.RequestType == "PublicSectorBudgetOverride" && w.ReferenceTable == "PurchaseOrder" &&
                            w.ReferenceId == purchaseOrderId && w.SubmittedBy == actorId &&
                            w.Amount == amount && w.FundCentreId == fundCentreId &&
                            w.Notes == overrideReason!.Trim() && w.Status == WorkflowStatus.Approved &&
                            w.ApprovalChainId != null, token);
                    if (overrideApproval == null || overrideApproval.Approvals.Count == 0 ||
                        overrideApproval.Approvals.Any(a => !a.Approved))
                        throw new InvalidOperationException("A budget override requires independent approval through the configured PublicSectorBudgetOverride approval chain before commitment.");
                }
                if (amount != purchaseOrder.Total)
                    throw new InvalidOperationException("The commitment amount must equal the approved purchase order total.");
                if (await _db.Commitments.AnyAsync(c => c.CompanyId == companyId && c.PurchaseOrderId == purchaseOrderId, token))
                    throw new InvalidOperationException("This purchase order already has a budget commitment.");

                var utilisation = await GetBudgetUtilizationAsync(companyId, fundCentreId, token);
                var exceedsBudget = utilisation.Available < amount;
                if (exceedsBudget && !allowOverride)
                    throw new InvalidOperationException(
                        $"Committing {amount:N2} would exceed available budget for {utilisation.Code} (available: {utilisation.Available:N2}). An authorised budget override is required.");

                var commitment = new Commitment
                {
                    CompanyId = companyId,
                    FundCentreId = fundCentreId,
                    PurchaseOrderId = purchaseOrderId,
                    Amount = amount,
                    Status = CommitmentStatus.Active,
                    CommittedDate = DateTime.UtcNow
                };
                _db.Commitments.Add(commitment);
                await AppendCommitmentLedgerEntryAsync(commitment, "Created", amount, 0m, amount,
                    allowOverride ? $"Approved budget override: {overrideReason!.Trim()}" : "Approved purchase order commitment",
                    purchaseOrder.PoNo, actorId, token);
                _audit.Record(companyId, actorId, allowOverride ? "BudgetCommitment.Override" : "BudgetCommitment.Created",
                    "PublicSector", nameof(Commitment), commitment.Id,
                    new { utilisation.Available, utilisation.Commitments, utilisation.Actuals },
                    new { amount, purchaseOrderId, fundCentreId, exceedsBudget, overrideReason }, ipAddress);
                await _db.SaveChangesAsync(token);
                return commitment;
            }, ct);
        }

        /// <summary>
        /// Applies an independently authorised, append-only adjustment to an active PO commitment.
        /// The original amount is retained in the ledger; reductions cannot cross realised expenditure.
        /// </summary>
        public Task<Commitment> AdjustCommitmentAsync(Guid companyId, Guid commitmentId, decimal amountDelta,
            string reason, string authorityEvidenceReference, Guid actorId, string idempotencyKey,
            CancellationToken ct = default, string? ipAddress = null,
            Guid? requiredOverrideWorkflowId = null)
        {
            if (amountDelta == 0m || string.IsNullOrWhiteSpace(reason) ||
                string.IsNullOrWhiteSpace(authorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
                throw new InvalidOperationException("A non-zero adjustment, reason, authority evidence and idempotency key are required.");

            return _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");

                // Match the existing budget -> PO -> commitment lock order used when creating
                // commitments. Re-read after all locks to prevent stale-value adjustments.
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{initial.PurchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitmentId:N}", token);

                var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");

                var sourceReference = $"COMMITMENT-ADJUSTMENT:{idempotencyKey.Trim()}";
                var ledgerReason = $"{reason.Trim()} | Authority evidence: {authorityEvidenceReference.Trim()}";
                var prior = await _db.CommitmentLedgerEntries.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.CommitmentId == commitmentId &&
                    x.EventType == "Adjusted" && x.SourceReference == sourceReference, token);
                if (prior != null)
                {
                    if (prior.ActorId != actorId || prior.AmountDelta != amountDelta ||
                        !string.Equals(prior.Reason, ledgerReason, StringComparison.Ordinal))
                        throw new InvalidOperationException("The adjustment idempotency key was already used with a different actor or payload.");
                    return commitment;
                }

                if (commitment.Status != CommitmentStatus.Active)
                    throw new InvalidOperationException("Only an active commitment can be adjusted.");
                var revisedAmount = commitment.Amount + amountDelta;
                if (revisedAmount <= 0m || revisedAmount < commitment.RealisedAmount)
                    throw new InvalidOperationException("The revised commitment must remain positive and cannot be lower than expenditure already realised.");

                var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == commitment.PurchaseOrderId, token)
                    ?? throw new InvalidOperationException("The commitment's purchase order no longer exists in this company.");
                if (purchaseOrder.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled) ||
                    purchaseOrder.FundCentreId != commitment.FundCentreId)
                    throw new InvalidOperationException("The commitment can only be adjusted while its purchase order remains approved against the same fund centre.");

                if (amountDelta > 0m)
                {
                    var utilisation = await GetBudgetUtilizationAsync(companyId, commitment.FundCentreId, token);
                    WorkflowRequest? approval = null;
                    if (requiredOverrideWorkflowId.HasValue || utilisation.Available < amountDelta)
                    {
                        approval = await _db.WorkflowRequests.Include(w => w.Approvals)
                            .FirstOrDefaultAsync(w => w.CompanyId == companyId &&
                                w.Id == requiredOverrideWorkflowId &&
                                w.RequestType == "PublicSectorBudgetOverride" &&
                                w.ReferenceTable == "PurchaseOrder" && w.ReferenceId == purchaseOrder.Id &&
                                w.SubmittedBy == actorId && w.Amount == amountDelta &&
                                w.FundCentreId == commitment.FundCentreId &&
                                w.Notes == reason.Trim() && w.Status == WorkflowStatus.Approved &&
                                w.ApprovalChainId != null, token);
                    }
                    if (utilisation.Available < amountDelta &&
                        (approval == null || approval.Approvals.Count == 0 || approval.Approvals.Any(a => !a.Approved)))
                        throw new InvalidOperationException($"The increase exceeds available budget ({utilisation.Available:N2}); an independently approved PublicSectorBudgetOverride for this exact increase is required.");
                    if (requiredOverrideWorkflowId.HasValue &&
                        (approval == null || approval.Approvals.Count == 0 || approval.Approvals.Any(a => !a.Approved)))
                        throw new InvalidOperationException("The supplied budget-override workflow does not match this actor, PO, fund centre, amount and reason or is not fully approved.");
                }
                else if (requiredOverrideWorkflowId.HasValue)
                {
                    throw new InvalidOperationException("A budget-override workflow can only authorise a positive commitment increase.");
                }

                await EnsureCommitmentOpeningBalanceAsync(commitment, actorId, token);
                var previousAmount = commitment.Amount;
                commitment.Amount = revisedAmount;
                // Persist the aggregate first inside this transaction. The PostgreSQL ledger
                // trigger validates the new event against the current commitment row.
                await _db.SaveChangesAsync(token);
                await AppendCommitmentLedgerEntryAsync(commitment, "Adjusted", amountDelta, 0m,
                    commitment.Amount - commitment.RealisedAmount, ledgerReason,
                    sourceReference, actorId, token);
                _audit.Record(companyId, actorId, "BudgetCommitment.Adjusted", "PublicSector",
                    nameof(Commitment), commitment.Id,
                    new { amount = previousAmount, outstanding = previousAmount - commitment.RealisedAmount },
                    new { amount = commitment.Amount, amountDelta, outstanding = commitment.Amount - commitment.RealisedAmount,
                        authorityEvidenceReference = authorityEvidenceReference.Trim(), purchaseOrderId = purchaseOrder.Id }, ipAddress);
                await _db.SaveChangesAsync(token);
                return commitment;
            }, ct);
        }

        /// <summary>
        /// Applies a posted AP invoice's base-currency expense amount against its PO encumbrance.
        /// Partial invoices reduce the remaining commitment; the encumbrance closes only when fully realised.
        /// This operation shares the posting transaction so GL actuals and budget commitments cannot diverge.
        /// </summary>
        public Task RealiseCommitmentAsync(Guid companyId, Guid commitmentId, decimal realisedAmount, CancellationToken ct = default, string? sourceReference = null)
        {
            if (realisedAmount <= 0m) throw new InvalidOperationException("A realised commitment amount must be greater than zero.");
            return _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{initial.PurchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitmentId:N}", token);
                var commitment = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");
                if (commitment.Status != CommitmentStatus.Active)
                    throw new InvalidOperationException("Only an active commitment can be realised.");
                var remaining = commitment.Amount - commitment.RealisedAmount;
                if (realisedAmount > remaining + 0.000001m)
                    throw new InvalidOperationException($"The invoice exceeds the remaining commitment ({remaining:N2}).");

                var actorId = _db.CurrentUserId
                    ?? throw new InvalidOperationException("An authenticated actor is required to record commitment realisation.");
                await EnsureCommitmentOpeningBalanceAsync(commitment, actorId, token);
                var previousRealisedAmount = commitment.RealisedAmount;
                commitment.RealisedAmount = Math.Min(commitment.Amount, commitment.RealisedAmount + realisedAmount);
                if (commitment.Amount - commitment.RealisedAmount <= 0.000001m)
                {
                    commitment.RealisedAmount = commitment.Amount;
                    commitment.Status = CommitmentStatus.Released;
                    commitment.ReleasedDate = DateTime.UtcNow;
                }
                var appliedRealisedAmount = commitment.RealisedAmount - previousRealisedAmount;
                // The database guard validates the event against the persisted aggregate.
                // Both writes remain inside the same transaction and advisory locks.
                await _db.SaveChangesAsync(token);
                await AppendCommitmentLedgerEntryAsync(commitment, "Realised", 0m, appliedRealisedAmount,
                    commitment.Status == CommitmentStatus.Active ? commitment.Amount - commitment.RealisedAmount : 0m,
                    "Posted AP invoice realisation",
                    string.IsNullOrWhiteSpace(sourceReference) ? $"COMMITMENT:{commitment.Id:D}" : sourceReference.Trim(),
                    actorId, token);
                _audit.Record(companyId, actorId, "BudgetCommitment.Realised", "PublicSector",
                    nameof(Commitment), commitment.Id,
                    new { previousRealisedAmount },
                    new { invoiceRealisedAmount = realisedAmount, cumulativeRealisedAmount = commitment.RealisedAmount,
                        remainingCommitmentAmount = commitment.Amount - commitment.RealisedAmount });
                if (commitment.Status == CommitmentStatus.Released)
                    _audit.Record(companyId, actorId, "BudgetCommitment.Released", "PublicSector",
                        nameof(Commitment), commitment.Id,
                        new { status = CommitmentStatus.Active, realisedAmount = previousRealisedAmount },
                        new { status = commitment.Status, realisedAmount = commitment.RealisedAmount,
                            releasedDate = commitment.ReleasedDate, reason = "Fully realised by posted AP invoices" });
                await _db.SaveChangesAsync(token);
                return true;
            }, ct);
        }

        /// <summary>Append-only compensation for the realisation recorded by one AP invoice.</summary>
        public Task ReverseCommitmentRealisationAsync(Guid companyId, Guid commitmentId, string sourceReference, string reason, Guid actorId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(sourceReference) || string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("A source reference and reason are required.");
            return _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(c => c.CompanyId == companyId && c.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{initial.PurchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitmentId:N}", token);
                var commitment = await _db.Commitments.FirstAsync(c => c.CompanyId == companyId && c.Id == commitmentId, token);
                if (await _db.CommitmentLedgerEntries.AnyAsync(x => x.CompanyId == companyId && x.CommitmentId == commitmentId && x.EventType == "RealisationReversed" && x.SourceReference == sourceReference, token))
                    throw new InvalidOperationException("This AP invoice commitment realisation has already been reversed.");
                var originalRealisation = await _db.CommitmentLedgerEntries.Where(x => x.CompanyId == companyId && x.CommitmentId == commitmentId && x.EventType == "Realised" && x.SourceReference == sourceReference)
                    .SumAsync(x => (decimal?)x.RealisedAmountDelta, token) ?? 0m;
                if (originalRealisation <= 0m || commitment.RealisedAmount < originalRealisation)
                    throw new InvalidOperationException("The original AP commitment realisation is missing or does not reconcile to the current commitment.");
                await EnsureCommitmentOpeningBalanceAsync(commitment, actorId, token);
                var previousRealisedAmount = commitment.RealisedAmount;
                commitment.RealisedAmount = decimal.Round(commitment.RealisedAmount - originalRealisation, 6, MidpointRounding.AwayFromZero);
                if (commitment.Status == CommitmentStatus.Released) { commitment.Status = CommitmentStatus.Active; commitment.ReleasedDate = null; }
                var outstanding = commitment.Status == CommitmentStatus.Active ? commitment.Amount - commitment.RealisedAmount : 0m;
                // The database trigger validates each append-only ledger event against the
                // persisted aggregate. Persist the compensating aggregate state first, inside
                // this same transaction, before inserting the reversal event.
                await _db.SaveChangesAsync(token);
                await AppendCommitmentLedgerEntryAsync(commitment, "RealisationReversed", 0m, -originalRealisation, outstanding, reason.Trim(), sourceReference, actorId, token);
                _audit.Record(companyId, actorId, "BudgetCommitment.RealisationReversed", "PublicSector", nameof(Commitment), commitment.Id,
                    new { realisedAmount = previousRealisedAmount },
                    new { reversedAmount = originalRealisation, realisedAmount = commitment.RealisedAmount, outstandingCommitment = outstanding, sourceReference });
                await _db.SaveChangesAsync(token);
                return true;
            }, ct);
        }

        /// <summary>Idempotently releases a PO encumbrance. Repeated release attempts are retained in the audit log.</summary>
        public Task ReleaseCommitmentForPoAsync(Guid companyId, Guid purchaseOrderId, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.PurchaseOrderId == purchaseOrderId, token);
                if (initial == null) return false;
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{purchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{initial.Id:N}", token);
                var commitment = await _db.Commitments.FirstAsync(c =>
                    c.CompanyId == companyId && c.Id == initial.Id, token);
                return await ReleaseCommitmentLockedAsync(commitment, "Purchase order release request", token);
            }, ct);

        /// <summary>Releases a specific encumbrance when explicitly requested, keyed by Commitment.Id.</summary>
        public Task ReleaseCommitmentAsync(Guid companyId, Guid commitmentId, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.Id == commitmentId, token)
                    ?? throw new InvalidOperationException("Commitment not found in this company.");
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{initial.PurchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitmentId:N}", token);
                var commitment = await _db.Commitments.FirstAsync(c =>
                    c.CompanyId == companyId && c.Id == commitmentId, token);
                return await ReleaseCommitmentLockedAsync(commitment, "Explicit commitment release request", token);
            }, ct);

        private async Task<bool> ReleaseCommitmentLockedAsync(Commitment commitment, string reason, CancellationToken ct)
        {
            if (commitment.Status != CommitmentStatus.Active)
            {
                _audit.Record(commitment.CompanyId, _db.CurrentUserId, "BudgetCommitment.ReleaseNoOp", "PublicSector",
                    nameof(Commitment), commitment.Id,
                    new { status = commitment.Status, releasedDate = commitment.ReleasedDate },
                    new { reason, outcome = "No change; commitment is not active" });
                await _db.SaveChangesAsync(ct);
                return false;
            }

            var actorId = _db.CurrentUserId
                ?? throw new InvalidOperationException("An authenticated actor is required to record commitment release.");
            await EnsureCommitmentOpeningBalanceAsync(commitment, actorId, ct);
            var previousStatus = commitment.Status;
            var previousRealisedAmount = commitment.RealisedAmount;
            commitment.Status = CommitmentStatus.Released;
            commitment.ReleasedDate = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            await AppendCommitmentLedgerEntryAsync(commitment, "Released", 0m, 0m, 0m,
                reason, commitment.PurchaseOrderId.ToString("D"), actorId, ct);
            _audit.Record(commitment.CompanyId, actorId, "BudgetCommitment.Released", "PublicSector",
                nameof(Commitment), commitment.Id,
                new { status = previousStatus, realisedAmount = previousRealisedAmount },
                new { status = commitment.Status, releasedDate = commitment.ReleasedDate, reason });
            await _db.SaveChangesAsync(ct);
            return true;
        }

        /// <summary>Fully reverses a commitment on PO cancellation; duplicate cancellation is audited as a no-op.</summary>
        public Task CancelCommitmentForPoAsync(Guid companyId, Guid purchaseOrderId, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                var initial = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.PurchaseOrderId == purchaseOrderId, token);
                if (initial == null) return false;
                await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{initial.FundCentreId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{purchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{initial.Id:N}", token);
                var commitment = await _db.Commitments.FirstAsync(c =>
                    c.CompanyId == companyId && c.Id == initial.Id, token);
                if (commitment.Status != CommitmentStatus.Active)
                {
                    _audit.Record(companyId, _db.CurrentUserId, "BudgetCommitment.CancelNoOp", "PublicSector",
                        nameof(Commitment), commitment.Id,
                        new { status = commitment.Status, releasedDate = commitment.ReleasedDate },
                        new { reason = "Purchase order cancellation request; commitment is not active" });
                    await _db.SaveChangesAsync(token);
                    return false;
                }

                var actorId = _db.CurrentUserId
                    ?? throw new InvalidOperationException("An authenticated actor is required to record commitment cancellation.");
                await EnsureCommitmentOpeningBalanceAsync(commitment, actorId, token);
                var previousStatus = commitment.Status;
                commitment.Status = CommitmentStatus.Cancelled;
                commitment.ReleasedDate = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                await AppendCommitmentLedgerEntryAsync(commitment, "Cancelled", 0m, 0m, 0m,
                    "Purchase order cancellation", commitment.PurchaseOrderId.ToString("D"), actorId, token);
                _audit.Record(companyId, actorId, "BudgetCommitment.Cancelled", "PublicSector",
                    nameof(Commitment), commitment.Id,
                    new { status = previousStatus, realisedAmount = commitment.RealisedAmount },
                    new { status = commitment.Status, releasedDate = commitment.ReleasedDate });
                await _db.SaveChangesAsync(token);
                return true;
            }, ct);

        private void EnsureCompanyContext(Guid companyId)
        {
            if (_db.CurrentCompanyId != companyId)
                throw new UnauthorizedAccessException("Public-sector reconciliation must use the authenticated company context.");
        }

        public async Task<BudgetUtilization> GetBudgetUtilizationAsync(Guid companyId, Guid fundCentreId, CancellationToken ct = default)
        {
            var fc = await _db.FundCentres.FirstOrDefaultAsync(f => f.Id == fundCentreId && f.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Fund centre not found.");

            var totalAppropriation = fc.AppropriationAmount + fc.CarriedForwardAmount;
            var commitments = await _db.Commitments
                .Where(c => c.CompanyId == companyId && c.FundCentreId == fundCentreId && c.Status == CommitmentStatus.Active)
                .SumAsync(c => c.Amount - c.RealisedAmount, ct);

            EnsureCompanyContext(companyId);
            var fiscalStartMonth = await _db.Companies.IgnoreQueryFilters()
                .Where(c => c.Id == companyId && c.TenantId == _db.CurrentTenantId)
                .Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
            var periodStart = FiscalCalendar.FiscalYearStart(new DateTime(fc.FinancialYear, 12, 31), fiscalStartMonth);
            var periodEnd = periodStart.AddYears(1);

            // The posted GL is the authoritative actuals ledger. Restrict it to this fund centre's
            // financial year; AP headers are not counted because their expense journals already are.
            var expenseAccountIds = await _db.GlAccounts
                .Where(a => a.CompanyId == companyId && a.Type == GlAccountType.Expense)
                .Select(a => a.Id)
                .ToListAsync(ct);
            var actuals = await _db.JournalLines
                .Where(l => expenseAccountIds.Contains(l.GlAccountId) &&
                    l.FundCentreId == fundCentreId && l.JournalEntry!.CompanyId == companyId &&
                    l.JournalEntry.EntryDate >= periodStart && l.JournalEntry.EntryDate < periodEnd &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
                .SumAsync(l => l.BaseDebit - l.BaseCredit, ct);

            // A closed financial-year fund centre has no spendable balance, even when the
            // unexpended appropriation is reported as lapsed or carried forward.
            var available = fc.IsClosed ? 0m : totalAppropriation - commitments - actuals;
            var pctUtilised = totalAppropriation == 0 ? 0 : Math.Round((commitments + actuals) / totalAppropriation * 100, 2);

            return new BudgetUtilization(fc.Id, fc.Code, fc.Name, totalAppropriation, commitments, actuals, available, pctUtilised, pctUtilised > 90);
        }

        /// <summary>
        /// Reconciles a fund centre's appropriation, active encumbrances, append-only commitment
        /// ledger, posted AP invoice realisations and posted GL expense actuals. AP invoice values
        /// are not substituted for GL actuals: inventory/GRNI postings remain distinct from expense.
        /// </summary>
        public async Task<PublicSectorFundCentreReconciliation> GetFundCentreReconciliationAsync(
            Guid companyId, Guid fundCentreId, CancellationToken ct = default)
        {
            var fundCentre = await _db.FundCentres.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == fundCentreId, ct)
                ?? throw new InvalidOperationException("Fund centre not found in this company.");
            var commitments = await _db.Commitments.Where(x =>
                x.CompanyId == companyId && x.FundCentreId == fundCentreId)
                .OrderBy(x => x.PurchaseOrderId).ThenBy(x => x.Id).ToListAsync(ct);
            var commitmentIds = commitments.Select(x => x.Id).ToList();
            var ledgerEntries = commitmentIds.Count == 0
                ? new List<CommitmentLedgerEntry>()
                : await _db.CommitmentLedgerEntries.Where(x =>
                    x.CompanyId == companyId && commitmentIds.Contains(x.CommitmentId))
                    .OrderBy(x => x.CommitmentId).ThenBy(x => x.Sequence).ToListAsync(ct);
            var invoices = commitmentIds.Count == 0
                ? new List<ApInvoice>()
                : await _db.ApInvoices.Where(x => x.CompanyId == companyId &&
                    x.CommitmentId.HasValue && commitmentIds.Contains(x.CommitmentId.Value) &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid)).ToListAsync(ct);
            var invoiceJournalIds = invoices.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
            var invoiceJournals = invoiceJournalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == companyId && invoiceJournalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            var commitmentResults = new List<PublicSectorCommitmentReconciliationLine>(commitments.Count);
            var overallExceptions = new List<string>();
            foreach (var commitment in commitments)
            {
                var exceptions = new List<string>();
                var events = ledgerEntries.Where(x => x.CommitmentId == commitment.Id)
                    .OrderBy(x => x.Sequence).ToList();
                if (events.Count == 0)
                    exceptions.Add("The commitment has no append-only ledger opening/creation evidence.");
                else
                {
                    for (var i = 0; i < events.Count; i++)
                        if (events[i].Sequence != i + 1)
                            exceptions.Add("Commitment ledger sequence is not contiguous from one.");
                }

                var ledgerAmount = events.Sum(x => x.AmountDelta);
                var ledgerRealised = events.Sum(x => x.RealisedAmountDelta);
                var ledgerOutstanding = events.Count == 0 ? 0m : events[^1].OutstandingAmount;
                var expectedOutstanding = commitment.Status == CommitmentStatus.Active
                    ? commitment.Amount - commitment.RealisedAmount : 0m;
                var amountVariance = Math.Round(ledgerAmount - commitment.Amount, 6);
                var realisedVariance = Math.Round(ledgerRealised - commitment.RealisedAmount, 6);
                var outstandingVariance = Math.Round(ledgerOutstanding - expectedOutstanding, 6);
                if (Math.Abs(amountVariance) > 0.000001m)
                    exceptions.Add("Append-only commitment amount movements do not reconcile to the commitment control record.");
                if (Math.Abs(realisedVariance) > 0.000001m)
                    exceptions.Add("Append-only realised movements do not reconcile to the commitment control record.");
                if (Math.Abs(outstandingVariance) > 0.000001m)
                    exceptions.Add("The latest commitment ledger outstanding balance does not reconcile to commitment status and aggregate balances.");

                var commitmentInvoices = invoices.Where(x => x.CommitmentId == commitment.Id).ToList();
                decimal postedInvoiceAmount = 0m;
                foreach (var invoice in commitmentInvoices)
                {
                    var invoiceAmount = Math.Round(invoice.Subtotal * invoice.ExchangeRate, 2,
                        MidpointRounding.AwayFromZero);
                    postedInvoiceAmount += invoiceAmount;
                    if (invoice.PurchaseOrderId != commitment.PurchaseOrderId ||
                        invoice.FundCentreId != commitment.FundCentreId)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} does not retain the commitment's purchase order and fund-centre dimensions.");
                    if (!invoice.JournalEntryId.HasValue ||
                        !invoiceJournals.TryGetValue(invoice.JournalEntryId.Value, out var journal))
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} has no linked posted journal.");
                    else
                    {
                        if (journal.Source != JournalSource.AP || journal.Status != JournalStatus.Posted ||
                            journal.Reference != invoice.InvoiceNo)
                            exceptions.Add($"AP invoice {invoice.InvoiceNo} source journal is not a posted, matching AP journal.");
                        if (!journal.Lines.Any(x => x.FundCentreId == fundCentreId && x.Debit > 0m))
                            exceptions.Add($"AP invoice {invoice.InvoiceNo} has no fund-centre-tagged debit line in its GL journal.");
                    }

                    var expectedReference = $"AP:{invoice.InvoiceNo}:{invoice.Id:D}";
                    var matchingEvents = events.Where(x => x.EventType == "Realised" &&
                        x.SourceReference == expectedReference).ToList();
                    if (matchingEvents.Count != 1)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} must have exactly one linked commitment realisation event.");
                    else if (Math.Abs(matchingEvents[0].RealisedAmountDelta - invoiceAmount) > 0.000001m)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} commitment realisation differs from its posted functional/base amount.");
                }

                var apRealisationEvents = events.Where(x => x.EventType == "Realised" &&
                    x.SourceReference.StartsWith("AP:", StringComparison.Ordinal)).ToList();
                foreach (var apEvent in apRealisationEvents)
                    if (!commitmentInvoices.Any(x => apEvent.SourceReference == $"AP:{x.InvoiceNo}:{x.Id:D}"))
                        exceptions.Add($"Commitment realisation {apEvent.SourceReference} has no matching posted AP invoice.");
                var invoiceVariance = Math.Round(postedInvoiceAmount - commitment.RealisedAmount, 6);
                if (Math.Abs(invoiceVariance) > 0.000001m)
                    exceptions.Add("Posted AP invoice values do not reconcile to the commitment's cumulative realised amount.");

                var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == commitment.PurchaseOrderId, ct);
                if (purchaseOrder == null)
                    exceptions.Add("The commitment's source purchase order is missing from this company.");
                else if (commitment.Status == CommitmentStatus.Active &&
                    purchaseOrder.Status == PurchaseOrderStatus.Cancelled)
                    exceptions.Add("An active commitment remains against a cancelled purchase order.");

                commitmentResults.Add(new PublicSectorCommitmentReconciliationLine(
                    commitment.Id, commitment.PurchaseOrderId,
                    purchaseOrder?.PoNo ?? commitment.PurchaseOrderId.ToString("D"),
                    commitment.Status.ToString(), commitment.Amount, commitment.RealisedAmount,
                    ledgerAmount, ledgerRealised, ledgerOutstanding, postedInvoiceAmount,
                    amountVariance, realisedVariance, outstandingVariance, invoiceVariance,
                    exceptions.Count == 0, exceptions));
                overallExceptions.AddRange(exceptions.Select(x => $"Commitment {commitment.Id:D}: {x}"));
            }

            EnsureCompanyContext(companyId);
            var company = await _db.Companies.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.Id == companyId && x.TenantId == _db.CurrentTenantId, ct)
                ?? throw new InvalidOperationException("Company not found in the active tenant.");
            var periodStart = FiscalCalendar.FiscalYearStart(
                new DateTime(fundCentre.FinancialYear, 12, 31), company.FiscalYearStartMonth);
            var periodEnd = periodStart.AddYears(1);
            var expenseAccountIds = await _db.GlAccounts.Where(x =>
                x.CompanyId == companyId && x.Type == GlAccountType.Expense)
                .Select(x => x.Id).ToListAsync(ct);
            var postedGlActuals = await _db.JournalLines.Where(x =>
                expenseAccountIds.Contains(x.GlAccountId) && x.FundCentreId == fundCentreId &&
                x.JournalEntry!.CompanyId == companyId &&
                x.JournalEntry.EntryDate >= periodStart && x.JournalEntry.EntryDate < periodEnd &&
                (x.JournalEntry.Status == JournalStatus.Posted || x.JournalEntry.Status == JournalStatus.Reversed))
                .SumAsync(x => x.BaseDebit - x.BaseCredit, ct);
            var outstandingCommitments = commitments.Where(x => x.Status == CommitmentStatus.Active)
                .Sum(x => x.Amount - x.RealisedAmount);
            var totalBudget = fundCentre.AppropriationAmount + fundCentre.CarriedForwardAmount;
            var availableBudget = fundCentre.IsClosed ? 0m :
                Math.Round(totalBudget - outstandingCommitments - postedGlActuals, 6);
            var percentUtilised = totalBudget == 0m ? 0m :
                Math.Round((outstandingCommitments + postedGlActuals) / totalBudget * 100m, 2);

            return new PublicSectorFundCentreReconciliation(
                fundCentre.Id, fundCentre.Code, fundCentre.Name, fundCentre.FinancialYear,
                fundCentre.AppropriationAmount, fundCentre.CarriedForwardAmount, totalBudget,
                outstandingCommitments, postedGlActuals, availableBudget, percentUtilised,
                commitmentResults, overallExceptions, overallExceptions.Count == 0 &&
                    commitmentResults.All(x => x.Reconciled));
        }

        /// <summary>
        /// Vote/program/sub-program expenditure schedule. Encumbrances are shown separately from
        /// realised commitments, while actual expenditure is sourced only from posted GL journals.
        /// This prevents AP headers or commitment realisations from being double-counted as actuals.
        /// </summary>
        public async Task<List<PublicSectorExpenditureLine>> GetExpenditureReportAsync(
            Guid companyId, int financialYear, CancellationToken ct = default)
        {
            if (financialYear < 2000 || financialYear > 2200)
                throw new InvalidOperationException("A valid financial year is required.");

            var fundCentres = await _db.FundCentres
                .Where(f => f.CompanyId == companyId && f.FinancialYear == financialYear)
                .OrderBy(f => f.Level).ThenBy(f => f.Code)
                .ToListAsync(ct);
            if (fundCentres.Count == 0) return new List<PublicSectorExpenditureLine>();

            var fundCentreIds = fundCentres.Select(f => f.Id).ToList();
            var commitmentTotals = await _db.Commitments
                .Where(c => c.CompanyId == companyId && fundCentreIds.Contains(c.FundCentreId) &&
                    c.Status != CommitmentStatus.Cancelled)
                .GroupBy(c => c.FundCentreId)
                .Select(g => new
                {
                    FundCentreId = g.Key,
                    Committed = g.Sum(c => c.Amount),
                    Realised = g.Sum(c => c.RealisedAmount),
                    Outstanding = g.Where(c => c.Status == CommitmentStatus.Active)
                        .Sum(c => c.Amount - c.RealisedAmount)
                })
                .ToDictionaryAsync(x => x.FundCentreId, ct);

            var fiscalStartMonth = await _db.Companies.Where(c => c.Id == companyId)
                .Select(c => c.FiscalYearStartMonth).FirstOrDefaultAsync(ct);
            var periodStart = FiscalCalendar.FiscalYearStart(new DateTime(financialYear, 12, 31), fiscalStartMonth);
            var periodEnd = periodStart.AddYears(1);
            var expenseAccountIds = await _db.GlAccounts
                .Where(a => a.CompanyId == companyId && a.Type == GlAccountType.Expense)
                .Select(a => a.Id)
                .ToListAsync(ct);
            var actualTotals = await _db.JournalLines
                .Where(l => l.FundCentreId.HasValue && fundCentreIds.Contains(l.FundCentreId.Value) &&
                    expenseAccountIds.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == companyId &&
                    l.JournalEntry.EntryDate >= periodStart && l.JournalEntry.EntryDate < periodEnd &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
                .GroupBy(l => l.FundCentreId!.Value)
                .Select(g => new { FundCentreId = g.Key, Actuals = g.Sum(l => l.BaseDebit - l.BaseCredit) })
                .ToDictionaryAsync(x => x.FundCentreId, x => x.Actuals, ct);

            var byId = fundCentres.ToDictionary(f => f.Id);
            var report = new List<PublicSectorExpenditureLine>(fundCentres.Count);
            foreach (var fundCentre in fundCentres)
            {
                commitmentTotals.TryGetValue(fundCentre.Id, out var commitments);
                actualTotals.TryGetValue(fundCentre.Id, out var actuals);
                byId.TryGetValue(fundCentre.ParentId ?? Guid.Empty, out var parent);
                var appropriation = fundCentre.AppropriationAmount;
                var carriedForward = fundCentre.CarriedForwardAmount;
                var totalBudget = appropriation + carriedForward;
                var committed = commitments?.Committed ?? 0m;
                var realised = commitments?.Realised ?? 0m;
                var outstanding = commitments?.Outstanding ?? 0m;
                // Actual variance is appropriation less posted expense actuals (positive is
                // favourable underspend; negative is an overspend). Outstanding encumbrances
                // remain separately visible and are reflected in AvailableBudget, not actuals.
                var actualVariance = totalBudget - actuals;
                var actualVariancePercent = totalBudget == 0m ? 0m :
                    Math.Round(actualVariance / totalBudget * 100m, 2);
                var available = fundCentre.IsClosed ? 0m : totalBudget - outstanding - actuals;
                var utilised = totalBudget == 0m ? 0m :
                    Math.Round((outstanding + actuals) / totalBudget * 100m, 2);

                report.Add(new PublicSectorExpenditureLine(
                    fundCentre.Id, fundCentre.Code, fundCentre.Name, fundCentre.Level,
                    fundCentre.ParentId, parent?.Code, parent?.Name,
                    appropriation, carriedForward, totalBudget, committed, realised, outstanding,
                    actuals, actualVariance, actualVariancePercent, available, utilised,
                    fundCentre.LapsedAmount, fundCentre.IsClosed));
            }
            return report;
        }

        public async Task<List<BudgetUtilization>> GetAllBudgetUtilizationAsync(Guid companyId, int financialYear, CancellationToken ct = default)
        {
            var fundCentres = await _db.FundCentres.Where(f => f.CompanyId == companyId && f.FinancialYear == financialYear).ToListAsync(ct);
            var result = new List<BudgetUtilization>();
            foreach (var fc in fundCentres) result.Add(await GetBudgetUtilizationAsync(companyId, fc.Id, ct));
            return result;
        }

        /// <summary>Year-end workflow: computes the unexpended balance and either carries it forward
        /// (creating next year's fund centre pre-seeded with that balance) or lapses it to the
        /// appropriation surplus, per policy.</summary>
        public async Task<YearEndCloseResult> CloseYearEndAsync(Guid companyId, Guid fundCentreId, bool carryForward, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"public-sector-year-end:{companyId:N}:{fundCentreId:N}", token);
                var fc = await _db.FundCentres.FirstOrDefaultAsync(f => f.Id == fundCentreId && f.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Fund centre not found.");
                if (fc.IsClosed) throw new InvalidOperationException("This fund centre is already closed.");

                var utilisation = await GetBudgetUtilizationAsync(companyId, fundCentreId, token);
                var unexpended = utilisation.Available;
                var beforeClose = new
                {
                    fc.Code,
                    fc.Name,
                    fc.Level,
                    fc.FinancialYear,
                    fc.AppropriationAmount,
                    fc.CarriedForwardAmount,
                    utilisation.Commitments,
                    utilisation.Actuals,
                    utilisation.Available,
                    RequestedCarryForward = carryForward
                };

                Guid? nextParentId = null;
                if (carryForward && unexpended > 0 && fc.ParentId.HasValue)
                {
                    var priorParent = await _db.FundCentres.FirstOrDefaultAsync(
                        f => f.Id == fc.ParentId.Value && f.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The parent fund centre could not be found.");
                    var nextParent = await _db.FundCentres.FirstOrDefaultAsync(
                        f => f.CompanyId == companyId && f.Code == priorParent.Code &&
                             f.Level == priorParent.Level && f.FinancialYear == fc.FinancialYear + 1, token);
                    if (nextParent == null)
                        throw new InvalidOperationException(
                            "Carry forward the parent fund centre first so the next-year hierarchy remains intact.");
                    nextParentId = nextParent.Id;
                }

                Guid? newFundCentreId = null;
                if (carryForward && unexpended > 0)
                {
                    var alreadyExists = await _db.FundCentres.AnyAsync(
                        f => f.CompanyId == companyId && f.Code == fc.Code &&
                             f.FinancialYear == fc.FinancialYear + 1, token);
                    if (alreadyExists)
                        throw new InvalidOperationException("A next-year fund centre with this code already exists.");

                    var next = new FundCentre
                    {
                        CompanyId = companyId,
                        Code = fc.Code,
                        Name = fc.Name,
                        Level = fc.Level,
                        ParentId = nextParentId,
                        FinancialYear = fc.FinancialYear + 1,
                        AppropriationAmount = 0,
                        CarriedForwardAmount = unexpended
                    };
                    _db.FundCentres.Add(next);
                    fc.CarriedForwardAmount = 0; // moved forward, not double-counted in the old year
                    newFundCentreId = next.Id;
                }
                else if (unexpended > 0)
                {
                    fc.LapsedAmount = unexpended;
                }

                fc.IsClosed = true;
                _audit.Record(companyId, _db.CurrentUserId, "PublicSectorYearEnd.Closed", "PublicSector",
                    nameof(FundCentre), fc.Id,
                    beforeClose,
                    new
                    {
                        fc.IsClosed,
                        fc.CarriedForwardAmount,
                        fc.LapsedAmount,
                        UnexpendedBalance = unexpended,
                        CarriedForward = carryForward ? unexpended : 0m,
                        Lapsed = carryForward ? 0m : Math.Max(unexpended, 0m),
                        NewFundCentreId = newFundCentreId
                    });
                await _db.SaveChangesAsync(token);

                return new YearEndCloseResult(fundCentreId, unexpended,
                    carryForward ? unexpended : 0, carryForward ? 0 : Math.Max(unexpended, 0), newFundCentreId);
            }, ct);
        }

        /// <summary>
        /// Captures a cash-basis actual from a reconciled bank movement or an explicitly mapped
        /// AR/AP invoice-line allocation. Split AR/AP sources are recorded once per budget line;
        /// the complete allocation set must reconcile to the source amount before certification.
        /// </summary>
        public async Task<PublicSectorBudgetExecutionActual> CreateBudgetExecutionActualAsync(
            Guid companyId, Guid budgetVersionId, Guid budgetVersionLineId,
            PublicSectorBudgetActualEventKind eventKind, PublicSectorBudgetActualSourceKind sourceKind,
            Guid sourceRecordId, DateTime effectiveDate, CashFlowCategory cashFlowSection,
            Guid actorId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                if (companyId == Guid.Empty || sourceRecordId == Guid.Empty || actorId == Guid.Empty)
                    throw new InvalidOperationException("A company, source record and capturing actor are required.");
                // Creation and certification share this source lock. This prevents a
                // split AR/AP receipt allocation from being certified while another
                // allocation is being added to the same cash source.
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-budget-actual-source:{companyId:N}:{sourceKind}:{sourceRecordId:N}", token);
                if (sourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                    await _db.AcquireTransactionLockAsync(
                        $"ipsas24-cashbook-transfer-row:{companyId:N}:{sourceRecordId:N}", token);

            var version = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId &&
                x.Status == PublicSectorBudgetVersionStatus.Approved, token)
                ?? throw new InvalidOperationException("An approved budget version is required.");
            if (version.AccountingBasis != AccountingBasis.Cash)
                throw new InvalidOperationException("This capture endpoint is restricted to approved cash-basis budgets. Modified-cash treatment must be explicitly configured before it can be enabled.");
            var latestApprovedVersionId = await _db.PublicSectorBudgetVersions.Where(x =>
                    x.CompanyId == companyId && x.FinancialYear == version.FinancialYear &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved && x.AccountingBasis == AccountingBasis.Cash)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber)
                .Select(x => x.Id).FirstAsync(token);
            if (latestApprovedVersionId != version.Id)
                throw new InvalidOperationException("Cash actuals must be mapped to the latest approved budget version. Complete and approve the final revision before capturing execution actuals.");
            var line = await _db.PublicSectorBudgetVersionLines.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionLineId && x.BudgetVersionId == version.Id &&
                x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The budget line does not belong to the selected approved budget version.");
            if (effectiveDate < version.PeriodStart || effectiveDate >= version.PeriodEnd)
                throw new InvalidOperationException("The effective date falls outside the approved budget reporting period.");
            if (cashFlowSection is not (CashFlowCategory.Operating or CashFlowCategory.Investing or CashFlowCategory.Financing))
                throw new InvalidOperationException("A valid operating, investing or financing cash-flow classification is required.");
            var account = await _db.GlAccounts.FirstOrDefaultAsync(x =>
                x.Id == line.GlAccountId && x.CompanyId == companyId && x.IsActive, token)
                ?? throw new InvalidOperationException("The budget line GL account is unavailable.");
            if (account.CashFlowCategory != cashFlowSection)
                throw new InvalidOperationException("The selected cash-flow section does not match the budget line GL account's configured cash-flow classification.");

            var existingSourceAllocations = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                x.CompanyId == companyId && x.SourceKind == sourceKind &&
                x.SourceRecordId == sourceRecordId && !x.ReversalOfId.HasValue &&
                x.Status != PublicSectorBudgetActualStatus.Reversed).ToListAsync(token);
            if (await _db.PublicSectorCashSourceReconciliationLines.AnyAsync(line =>
                line.CompanyId == companyId && line.SourceRecordId == sourceRecordId &&
                _db.PublicSectorCashSourceSubmissions.Any(submission =>
                    submission.Id == line.CashSourceSubmissionId && submission.CompanyId == companyId &&
                    submission.BudgetVersionId == version.Id && submission.Status != "Rejected" &&
                    submission.RecordLevelStatus != "Rejected" &&
                    submission.SubmissionRevision == _db.PublicSectorCashSourceSubmissions
                        .Where(latest => latest.CompanyId == companyId &&
                            latest.ExpectedCashSourceId == submission.ExpectedCashSourceId)
                        .Max(latest => latest.SubmissionRevision)), token))
                throw new InvalidOperationException("This source record has already been reconciled or excluded in the latest active source revision. Complete a replacement source revision before creating a new actual.");
            if (sourceKind == PublicSectorBudgetActualSourceKind.BankTransaction && existingSourceAllocations.Count > 0 &&
                !await _db.SettlementComponentAllocations.AnyAsync(x => x.CompanyId == companyId &&
                    x.SettlementKind == "TX" && x.SettlementAllocationId == sourceRecordId, token))
                throw new InvalidOperationException("A bank transaction is captured once unless it is an explicitly allocated WHT remittance.");
            if (existingSourceAllocations.Any(x => x.BudgetVersionLineId == line.Id))
                throw new InvalidOperationException("This source transaction has already been allocated to the selected budget line.");
            if (existingSourceAllocations.Any(x => x.Status == PublicSectorBudgetActualStatus.Certified))
                throw new InvalidOperationException("A source transaction cannot receive additional allocations after any allocation has been certified.");

            decimal amount;
            string currency;
            DateTime sourceDate;
            string sourceReference;
            if (eventKind != PublicSectorBudgetActualEventKind.CashReceipt &&
                eventKind != PublicSectorBudgetActualEventKind.CashPayment)
                throw new InvalidOperationException("A supported cash receipt or cash payment event type is required.");
            var isReceipt = eventKind == PublicSectorBudgetActualEventKind.CashReceipt;

            if (sourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
            {
                var evidence = await GetAuthenticatedExternalCashbookActualSourceAsync(companyId, version.Id, sourceRecordId, token);
                var row = evidence.Transaction;
                var batch = evidence.Batch;
                if (row.IsReversal)
                    throw new InvalidOperationException("A reversal row cannot be certified as a positive IPSAS 24 cash actual. Signed reversal-chain accounting is not yet supported.");
                var receiptInSourceLedger = batch.CreditsIncreaseBalance ? row.Credit > 0m : row.Debit > 0m;
                if (isReceipt != receiptInSourceLedger)
                    throw new InvalidOperationException("The cash receipt/payment event does not agree with the approved external cashbook debit/credit balance convention.");
                var mappedGlCode = await _db.GlAccounts.Where(x =>
                    x.Id == line.GlAccountId && x.CompanyId == companyId && x.IsActive)
                    .Select(x => x.Code).SingleOrDefaultAsync(token);
                var matchingBudgetLines = await _db.PublicSectorBudgetVersionLines.Where(x =>
                    x.CompanyId == companyId && x.BudgetVersionId == version.Id &&
                    x.GlAccountId == line.GlAccountId).Select(x => x.Id).ToListAsync(token);
                if (string.IsNullOrWhiteSpace(mappedGlCode) ||
                    !string.Equals(row.ExternalAccountCode, mappedGlCode, StringComparison.Ordinal) ||
                    matchingBudgetLines.Count != 1 || matchingBudgetLines[0] != line.Id)
                    throw new InvalidOperationException("An external cashbook account must match the budget line GL account code exactly, and that GL account must resolve to one unambiguous line in the approved budget version. Ambiguous or inferred account mappings are blocked.");
                amount = Math.Max(row.Debit, row.Credit);
                currency = row.Currency;
                sourceDate = row.TransactionDate;
                sourceReference = string.IsNullOrWhiteSpace(row.SourceDocumentReference) ? row.ExternalTransactionId : row.SourceDocumentReference;
            }
            else if (sourceKind == PublicSectorBudgetActualSourceKind.BankTransaction)
            {
                var source = await _db.BankTransactions.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId && x.IsReconciled, token)
                    ?? throw new InvalidOperationException("A reconciled bank transaction is required as cash evidence.");
                if (!source.JournalEntryId.HasValue || !await _db.JournalEntries.AnyAsync(x =>
                    x.Id == source.JournalEntryId.Value && x.CompanyId == companyId && x.Status == JournalStatus.Posted, token))
                    throw new InvalidOperationException("The reconciled bank transaction must be linked to a posted journal entry.");
                var whtRemittanceAmount = await CalculateWhtRemittanceBudgetAmountAsync(companyId, source,
                    line.GlAccountId, line.FundCentreId, line.CostCentreId, token);
                if (whtRemittanceAmount.HasValue)
                {
                    if (isReceipt || source.Debit <= 0m || source.Credit != 0m || whtRemittanceAmount.Value <= 0m)
                        throw new InvalidOperationException("A WHT remittance is an outgoing cash payment and must have an included amount under its approved tax policy.");
                    amount = whtRemittanceAmount.Value;
                }
                else
                {
                    amount = isReceipt ? source.Credit : source.Debit;
                    if (amount <= 0m || (isReceipt ? source.Debit != 0m : source.Credit != 0m))
                        throw new InvalidOperationException("The bank transaction direction and amount do not match the selected cash event type.");
                    var mappedJournalAmount = await _db.JournalLines.Where(x =>
                        x.JournalEntryId == source.JournalEntryId.Value && x.GlAccountId == line.GlAccountId &&
                        x.FundCentreId == line.FundCentreId && x.CostCentreId == line.CostCentreId)
                        .SumAsync(x => isReceipt ? x.Credit - x.Debit : x.Debit - x.Credit, token);
                    if (mappedJournalAmount != amount)
                        throw new InvalidOperationException("The posted journal does not contain an exact matching amount for this budget line, Fund Centre and cost centre.");
                }
                var bank = await _db.BankAccounts.FirstOrDefaultAsync(x =>
                    x.Id == source.BankAccountId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The source bank account is not available to this company.");
                currency = bank.Currency;
                sourceDate = source.TransactionDate;
                sourceReference = string.IsNullOrWhiteSpace(source.Reference) ? source.Id.ToString("N") : source.Reference!;
            }
            else if (sourceKind == PublicSectorBudgetActualSourceKind.ArReceipt && isReceipt)
            {
                var receipt = await _db.ArReceipts.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The AR receipt was not found in this company.");
                if (!receipt.JournalEntryId.HasValue ||
                    !await _db.JournalEntries.AnyAsync(x => x.Id == receipt.JournalEntryId.Value &&
                        x.CompanyId == companyId && x.Status == JournalStatus.Posted, token))
                    throw new InvalidOperationException("The AR receipt must be posted to the general ledger before budget capture.");
                var allocations = await _db.ArReceiptAllocations.Where(x => x.ArReceiptId == receipt.Id).ToListAsync(token);
                if (allocations.Count == 0 || allocations.Any(x => x.AmountApplied <= 0m) ||
                    allocations.Select(x => x.ArInvoiceId).Distinct().Count() != allocations.Count ||
                    allocations.Sum(x => x.AmountApplied) != receipt.Amount)
                    throw new InvalidOperationException("The AR receipt must be fully allocated across its invoice settlements before IPSAS 24 capture.");
                var invoiceIds = allocations.Select(x => x.ArInvoiceId).Distinct().ToArray();
                var invoices = await _db.ArInvoices.Where(x =>
                    x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(token);
                if (invoices.Count != invoiceIds.Length)
                    throw new InvalidOperationException("Every AR receipt allocation must reference an invoice belonging to this company.");
                amount = 0m;
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(x => x.Id == allocation.ArInvoiceId);
                    if (invoice.CustomerId != receipt.CustomerId ||
                        (invoice.Status != InvoiceStatus.Paid && invoice.Status != InvoiceStatus.Partial) ||
                        !invoice.FundCentreId.HasValue || invoice.Currency != receipt.Currency ||
                        invoice.Total < allocation.AmountApplied || invoice.Outstanding < 0m ||
                        (invoice.Status == InvoiceStatus.Paid && invoice.Outstanding > 0.000001m) ||
                        (invoice.Status == InvoiceStatus.Partial && invoice.Outstanding <= 0m) ||
                        !invoice.JournalEntryId.HasValue ||
                        !await _db.JournalEntries.AnyAsync(x => x.Id == invoice.JournalEntryId.Value &&
                            x.CompanyId == companyId && x.Status == JournalStatus.Posted, token))
                        throw new InvalidOperationException("AR capture requires a posted invoice, valid customer settlement and explicit Fund Centre.");
                    var invoiceLines = await _db.ArInvoiceLines.Where(x => x.ArInvoiceId == invoice.Id).ToListAsync(token);
                    var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                        x.InvoiceKind == "AR" && x.InvoiceId == invoice.Id).ToListAsync(token);
                    if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineTotal) != invoice.Total ||
                        taxComponents.Sum(x => x.Amount) != invoice.VatAmount)
                        throw new InvalidOperationException("AR invoice lines and immutable tax-component snapshots must reconcile to the posted invoice.");
                    foreach (var taxGroup in taxComponents.GroupBy(x => x.JournalLineId))
                    {
                        var taxJournalLine = await _db.JournalLines.SingleOrDefaultAsync(x =>
                            x.Id == taxGroup.Key && x.JournalEntryId == invoice.JournalEntryId.Value &&
                            x.TaxCodeId == taxGroup.First().TaxCodeId && x.GlAccountId == taxGroup.First().GlAccountId, token);
                        if (taxJournalLine == null || taxJournalLine.Credit - taxJournalLine.Debit != taxGroup.Sum(x => x.Amount))
                            throw new InvalidOperationException("AR tax components do not reconcile to their exact posted journal line.");
                    }
                    var componentAllocations = await _db.SettlementComponentAllocations.Where(x =>
                        x.CompanyId == companyId && x.SettlementKind == "AR" &&
                        x.SettlementAllocationId == allocation.Id && x.InvoiceId == invoice.Id).ToListAsync(token);
                    if (componentAllocations.Count == 0 || componentAllocations.Sum(x => x.AmountApplied) != allocation.AmountApplied)
                        throw new InvalidOperationException("AR receipt settlement must be explicitly allocated to invoice lines and tax components.");
                    foreach (var componentAllocation in componentAllocations)
                    {
                        Guid componentGl;
                        Guid componentFund;
                        Guid? componentCost;
                        if (componentAllocation.ComponentKind == SettlementComponentKind.InvoiceLine)
                        {
                            var invoiceLine = invoiceLines.SingleOrDefault(x => x.Id == componentAllocation.InvoiceLineId)
                                ?? throw new InvalidOperationException("AR settlement references an invoice line outside its invoice.");
                            componentGl = invoiceLine.GlAccountId;
                            componentFund = invoice.FundCentreId.Value;
                            componentCost = invoiceLine.CostCentreId;
                            var postedRevenue = await _db.JournalLines.Where(x =>
                                x.JournalEntryId == invoice.JournalEntryId.Value && x.GlAccountId == componentGl &&
                                x.FundCentreId == componentFund && x.CostCentreId == componentCost)
                                .SumAsync(x => x.Credit - x.Debit, token);
                            if (postedRevenue != invoiceLines.Where(x => x.GlAccountId == componentGl &&
                                x.CostCentreId == componentCost).Sum(x => x.LineSubtotal))
                                throw new InvalidOperationException("The AR invoice revenue journal does not support the selected invoice-line dimensions.");
                        }
                        else
                        {
                            var tax = taxComponents.SingleOrDefault(x => x.Id == componentAllocation.TaxComponentId)
                                ?? throw new InvalidOperationException("AR settlement references a tax component outside its invoice.");
                            var policy = await GetApprovedTaxBudgetPolicyAsync(companyId, tax, receipt.ReceiptDate, token);
                            if (policy.Treatment == TaxBudgetTreatment.ExcludeFromBudgetActual) continue;
                            if (policy.Treatment == TaxBudgetTreatment.SeparateClassification)
                            {
                                componentGl = policy.BudgetGlAccountId!.Value;
                                componentFund = policy.FundCentreId!.Value;
                                componentCost = policy.CostCentreId;
                            }
                            else
                            {
                                var invoiceLine = invoiceLines.Single(x => x.Id == tax.InvoiceLineId);
                                componentGl = invoiceLine.GlAccountId;
                                componentFund = invoice.FundCentreId.Value;
                                componentCost = invoiceLine.CostCentreId;
                            }
                        }
                        if (componentGl == line.GlAccountId && componentFund == line.FundCentreId &&
                            componentCost == line.CostCentreId)
                            amount += componentAllocation.AmountApplied;
                    }
                }
                if (amount <= 0m)
                    throw new InvalidOperationException("The selected budget line has no amount under the approved AR tax-treatment policy.");
                var receiptBankCandidates = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.Currency == receipt.Currency &&
                    _db.JournalLines.Any(j => j.JournalEntryId == receipt.JournalEntryId.Value &&
                        j.GlAccountId == x.GlAccountId && j.Debit - j.Credit == receipt.Amount)).ToListAsync(token);
                var bank = receiptBankCandidates.Count == 1 ? receiptBankCandidates[0] : null;
                if (bank == null)
                    throw new InvalidOperationException("The posted AR receipt must identify exactly one company bank account through its bank GL journal leg and currency.");
                var bankLeg = await _db.JournalLines.Where(x =>
                    x.JournalEntryId == receipt.JournalEntryId.Value && x.GlAccountId == bank.GlAccountId)
                    .SumAsync(x => x.Debit - x.Credit, token);
                if (bankLeg != receipt.Amount)
                    throw new InvalidOperationException("The posted AR receipt journal does not contain the exact bank debit for the receipt amount.");
                currency = receipt.Currency;
                sourceDate = receipt.ReceiptDate;
                sourceReference = string.IsNullOrWhiteSpace(receipt.ReceiptNo) ? receipt.Id.ToString("N") : receipt.ReceiptNo;
            }
            else if (sourceKind == PublicSectorBudgetActualSourceKind.ApPayment && !isReceipt)
            {
                var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                    x.Id == sourceRecordId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The AP payment was not found in this company.");
                if (!payment.JournalEntryId.HasValue ||
                    !await _db.JournalEntries.AnyAsync(x => x.Id == payment.JournalEntryId.Value &&
                        x.CompanyId == companyId && x.Status == JournalStatus.Posted, token))
                    throw new InvalidOperationException("The AP payment must be posted to the general ledger before budget capture.");
                if (!payment.PreparedBy.HasValue || !payment.AuthorisedBy.HasValue ||
                    payment.PreparedBy == payment.AuthorisedBy || !payment.AuthorisedAt.HasValue)
                    throw new InvalidOperationException("The AP payment requires a recorded independent authorisation before budget capture.");
                var allocations = await _db.ApPaymentAllocations.Where(x => x.ApPaymentId == payment.Id).ToListAsync(token);
                if (allocations.Count == 0 || allocations.Any(x => x.AmountApplied <= 0m) ||
                    allocations.Select(x => x.ApInvoiceId).Distinct().Count() != allocations.Count ||
                    allocations.Sum(x => x.AmountApplied) != payment.Amount)
                    throw new InvalidOperationException("The AP payment must be fully allocated across its invoice settlements before IPSAS 24 capture.");
                var invoiceIds = allocations.Select(x => x.ApInvoiceId).Distinct().ToArray();
                var invoices = await _db.ApInvoices.Where(x =>
                    x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(token);
                if (invoices.Count != invoiceIds.Length)
                    throw new InvalidOperationException("Every AP payment allocation must reference an invoice belonging to this company.");
                amount = 0m;
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(x => x.Id == allocation.ApInvoiceId);
                    if (invoice.SupplierId != payment.SupplierId ||
                        (invoice.Status != InvoiceStatus.Paid && invoice.Status != InvoiceStatus.Partial) ||
                        !invoice.FundCentreId.HasValue || invoice.Currency != payment.Currency ||
                        invoice.Total - invoice.WhtAmount < allocation.AmountApplied || invoice.Outstanding < 0m ||
                        (invoice.Status == InvoiceStatus.Paid && invoice.Outstanding > 0.000001m) ||
                        (invoice.Status == InvoiceStatus.Partial && invoice.Outstanding <= 0m) ||
                        !invoice.JournalEntryId.HasValue ||
                        !await _db.JournalEntries.AnyAsync(x => x.Id == invoice.JournalEntryId.Value &&
                            x.CompanyId == companyId && x.Status == JournalStatus.Posted, token))
                        throw new InvalidOperationException("AP capture requires a posted invoice, valid supplier cash settlement and explicit Fund Centre.");
                    var invoiceLines = await _db.ApInvoiceLines.Where(x => x.ApInvoiceId == invoice.Id).ToListAsync(token);
                    var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                        x.InvoiceKind == "AP" && x.InvoiceId == invoice.Id).ToListAsync(token);
                    if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineTotal) != invoice.Total ||
                        taxComponents.Where(x => x.TaxType == TaxType.VAT).Sum(x => x.Amount) != invoice.VatAmount ||
                        taxComponents.Where(x => x.TaxType == TaxType.WHT).Sum(x => x.Amount) != invoice.WhtAmount)
                        throw new InvalidOperationException("AP invoice lines and immutable VAT/WHT component snapshots must reconcile to the posted invoice.");
                    foreach (var taxGroup in taxComponents.GroupBy(x => x.JournalLineId))
                    {
                        var taxJournalLine = await _db.JournalLines.SingleOrDefaultAsync(x =>
                            x.Id == taxGroup.Key && x.JournalEntryId == invoice.JournalEntryId.Value &&
                            x.GlAccountId == taxGroup.First().GlAccountId, token);
                        var postedTaxAmount = taxGroup.First().TaxType == TaxType.WHT
                            ? taxJournalLine == null ? 0m : taxJournalLine.Credit - taxJournalLine.Debit
                            : taxJournalLine == null ? 0m : taxJournalLine.Debit - taxJournalLine.Credit;
                        if (taxJournalLine == null || postedTaxAmount != taxGroup.Sum(x => x.Amount))
                            throw new InvalidOperationException("AP tax components do not reconcile to their exact posted journal line.");
                    }
                    foreach (var whtComponent in taxComponents.Where(x => x.TaxType == TaxType.WHT))
                        await GetApprovedTaxBudgetPolicyAsync(companyId, whtComponent, payment.PaymentDate, token);
                    var componentAllocations = await _db.SettlementComponentAllocations.Where(x =>
                        x.CompanyId == companyId && x.SettlementKind == "AP" &&
                        x.SettlementAllocationId == allocation.Id && x.InvoiceId == invoice.Id).ToListAsync(token);
                    if (componentAllocations.Count == 0 || componentAllocations.Sum(x => x.AmountApplied) != allocation.AmountApplied)
                        throw new InvalidOperationException("AP payment settlement must be explicitly allocated to invoice lines and VAT components. WHT is excluded from supplier cash.");
                    foreach (var componentAllocation in componentAllocations)
                    {
                        Guid componentGl;
                        Guid componentFund;
                        Guid? componentCost;
                        if (componentAllocation.ComponentKind == SettlementComponentKind.InvoiceLine)
                        {
                            var invoiceLine = invoiceLines.SingleOrDefault(x => x.Id == componentAllocation.InvoiceLineId)
                                ?? throw new InvalidOperationException("AP settlement references an invoice line outside its invoice.");
                            componentGl = invoiceLine.GlAccountId;
                            componentFund = invoice.FundCentreId.Value;
                            componentCost = invoiceLine.CostCentreId;
                            var postedExpense = await _db.JournalLines.Where(x =>
                                x.JournalEntryId == invoice.JournalEntryId.Value && x.GlAccountId == componentGl &&
                                x.FundCentreId == componentFund && x.CostCentreId == componentCost)
                                .SumAsync(x => x.Debit - x.Credit, token);
                            if (postedExpense != invoiceLines.Where(x => x.GlAccountId == componentGl &&
                                x.CostCentreId == componentCost).Sum(x => x.LineSubtotal))
                                throw new InvalidOperationException("The AP invoice expense journal does not support the selected invoice-line dimensions.");
                        }
                        else
                        {
                            var tax = taxComponents.SingleOrDefault(x => x.Id == componentAllocation.TaxComponentId)
                                ?? throw new InvalidOperationException("AP settlement references a tax component outside its invoice.");
                            if (tax.TaxType != TaxType.VAT)
                                throw new InvalidOperationException("WHT is not supplier cash and must be remitted using separate bank/payment evidence.");
                            var policy = await GetApprovedTaxBudgetPolicyAsync(companyId, tax, payment.PaymentDate, token);
                            if (policy.Treatment == TaxBudgetTreatment.ExcludeFromBudgetActual) continue;
                            if (policy.Treatment == TaxBudgetTreatment.SeparateClassification)
                            {
                                componentGl = policy.BudgetGlAccountId!.Value;
                                componentFund = policy.FundCentreId!.Value;
                                componentCost = policy.CostCentreId;
                            }
                            else
                            {
                                var invoiceLine = invoiceLines.Single(x => x.Id == tax.InvoiceLineId);
                                componentGl = invoiceLine.GlAccountId;
                                componentFund = invoice.FundCentreId.Value;
                                componentCost = invoiceLine.CostCentreId;
                            }
                        }
                        if (componentGl == line.GlAccountId && componentFund == line.FundCentreId &&
                            componentCost == line.CostCentreId)
                            amount += componentAllocation.AmountApplied;
                    }
                }
                if (amount <= 0m)
                    throw new InvalidOperationException("The selected budget line has no amount under the approved AP tax-treatment policy.");
                var paymentBankCandidates = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.Currency == payment.Currency &&
                    _db.JournalLines.Any(j => j.JournalEntryId == payment.JournalEntryId.Value &&
                        j.GlAccountId == x.GlAccountId && j.Credit - j.Debit == payment.Amount)).ToListAsync(token);
                var bank = paymentBankCandidates.Count == 1 ? paymentBankCandidates[0] : null;
                if (bank == null)
                    throw new InvalidOperationException("The posted AP payment must identify exactly one company bank account through its bank GL journal leg and currency.");
                var bankLeg = await _db.JournalLines.Where(x =>
                    x.JournalEntryId == payment.JournalEntryId.Value && x.GlAccountId == bank.GlAccountId)
                    .SumAsync(x => x.Credit - x.Debit, token);
                if (bankLeg != payment.Amount)
                    throw new InvalidOperationException("The posted AP payment journal does not contain the exact bank credit for the payment amount.");
                currency = payment.Currency;
                sourceDate = payment.PaymentDate;
                sourceReference = string.IsNullOrWhiteSpace(payment.PaymentNo) ? payment.Id.ToString("N") : payment.PaymentNo;
            }
            else
            {
                throw new InvalidOperationException("The selected cash event type is not supported by the specified source adapter.");
            }

            if (effectiveDate.Date != sourceDate.Date)
                throw new InvalidOperationException("The budget effective date must match the reconciled bank transaction date. Report timing differences through the separately approved IPSAS 24 reconciliation workflow.");
            if (amount <= 0m)
                throw new InvalidOperationException("The source amount must be positive.");

            // Translate at the source effective/value date using the most recent controlled
            // direct or inverse company rate. Foreign-currency capture fails closed unless
            // the selected rate has a named source and immutable source reference.
            var sourceCurrency = currency.Trim().ToUpperInvariant();
            var budgetCurrency = version.Currency.Trim().ToUpperInvariant();
            decimal rateToBudget = 1m;
            DateTime rateDate = sourceDate.Date;
            string rateSource = "IDENTITY";
            string rateSourceReference = "Source and budget currencies are identical; no conversion applied.";
            var inverseRate = false;
            Guid? exchangeRateApprovedBy = null;
            DateTime? exchangeRateApprovedAt = null;
            if (!string.Equals(sourceCurrency, budgetCurrency, StringComparison.Ordinal))
            {
                var directRates = await _db.ExchangeRates.Where(x =>
                    x.CompanyId == companyId && x.FromCurrency.ToUpper() == sourceCurrency &&
                    x.ToCurrency.ToUpper() == budgetCurrency && x.RateDate <= sourceDate && x.RateDate >= sourceDate.Date.AddDays(-7) && x.Rate > 0m &&
                    x.CreatedBy.HasValue && x.ApprovedBy.HasValue && x.ApprovedAt.HasValue && x.CreatedBy != x.ApprovedBy)
                    .ToListAsync(token);
                var inverseRates = await _db.ExchangeRates.Where(x =>
                    x.CompanyId == companyId && x.FromCurrency.ToUpper() == budgetCurrency &&
                    x.ToCurrency.ToUpper() == sourceCurrency && x.RateDate <= sourceDate &&
                    x.RateDate >= sourceDate.Date.AddDays(-7) && x.Rate > 0m &&
                    x.CreatedBy.HasValue && x.ApprovedBy.HasValue && x.ApprovedAt.HasValue &&
                    x.CreatedBy != x.ApprovedBy)
                    .ToListAsync(token);
                var selected = ExchangeRateResolver.SelectEffectiveRate(directRates, inverseRates, sourceDate);
                if (selected == null)
                    throw new InvalidOperationException($"No effective exchange rate exists for {sourceCurrency}/{budgetCurrency} on {sourceDate:yyyy-MM-dd}.");
                if (string.IsNullOrWhiteSpace(selected.Rate.RateSource) ||
                    string.Equals(selected.Rate.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(selected.Rate.SourceReference))
                    throw new InvalidOperationException("The selected exchange rate must carry a named rate source and source-document reference before IPSAS 24 capture.");
                inverseRate = selected.IsInverse;
                rateToBudget = inverseRate ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                if (rateToBudget <= 0m)
                    throw new InvalidOperationException("The selected exchange rate does not produce a positive budget-currency conversion rate.");
                rateDate = selected.Rate.RateDate.Date;
                rateSource = selected.Rate.RateSource.Trim();
                rateSourceReference = selected.Rate.SourceReference.Trim();
                exchangeRateApprovedBy = selected.Rate.ApprovedBy;
                exchangeRateApprovedAt = selected.Rate.ApprovedAt;
            }
            if (line.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                x.Id == line.CostCentreId.Value && x.CompanyId == companyId && x.IsActive, token))
                throw new InvalidOperationException("The budget line cost centre is not active in this company.");
            var budgetAmount = decimal.Round(amount * rateToBudget, 6, MidpointRounding.AwayFromZero);
            if (budgetAmount <= 0m)
                throw new InvalidOperationException("The translated budget-currency amount rounds to zero at the ledger precision.");

            var actual = new PublicSectorBudgetExecutionActual
            {
                CompanyId = companyId, FinancialYear = version.FinancialYear,
                BudgetVersionId = version.Id, BudgetVersionLineId = line.Id,
                FundCentreId = line.FundCentreId, GlAccountId = line.GlAccountId, CostCentreId = line.CostCentreId,
                EventKind = eventKind, SourceKind = sourceKind, SourceRecordId = sourceRecordId,
                SourceReference = sourceReference, SourceDate = sourceDate, EffectiveDate = effectiveDate,
                Currency = sourceCurrency, SourceAmount = amount, Amount = budgetAmount,
                ExchangeRateToBudgetCurrency = rateToBudget, ExchangeRateDate = rateDate,
                ExchangeRateSource = rateSource, ExchangeRateSourceReference = rateSourceReference,
                ExchangeRateIsInverse = inverseRate,
                ExchangeRateApprovedBy = exchangeRateApprovedBy,
                ExchangeRateApprovedAt = exchangeRateApprovedAt,
                CashFlowSection = cashFlowSection, Status = PublicSectorBudgetActualStatus.Draft,
                CreatedBy = actorId
            };
            _db.PublicSectorBudgetExecutionActuals.Add(actual);
            _audit.Record(companyId, actorId, "PublicSectorBudgetExecutionActual.Created", "PublicSector",
                nameof(PublicSectorBudgetExecutionActual), actual.Id, null,
                new { actual.FinancialYear, actual.BudgetVersionId, actual.BudgetVersionLineId,
                    actual.EventKind, actual.SourceKind, actual.SourceRecordId, actual.SourceReference,
                    actual.SourceDate, actual.EffectiveDate, actual.Currency, actual.SourceAmount, actual.Amount,
                    actual.ExchangeRateToBudgetCurrency, actual.ExchangeRateDate, actual.ExchangeRateSource,
                    actual.ExchangeRateSourceReference, actual.ExchangeRateIsInverse,
                    actual.ExchangeRateApprovedBy, actual.ExchangeRateApprovedAt, actual.CashFlowSection });
            await _db.SaveChangesAsync(token);
            return actual;
            }, ct);
        }

        private async Task<(ExternalCashbookImportedTransaction Original, ExternalCashbookImportBatch OriginalBatch,
            ExternalCashbookImportedTransaction Reversal, ExternalCashbookImportBatch ReversalBatch)>
            GetAuthenticatedExternalCashbookReversalEvidenceAsync(Guid companyId, Guid budgetVersionId,
                Guid originalSourceRecordId, Guid reversalSourceRecordId, Guid? ignoreActualId, CancellationToken ct)
        {
            if (originalSourceRecordId == reversalSourceRecordId)
                throw new InvalidOperationException("A source-linked reversal must use a distinct imported cashbook reversal row.");

            var originalEvidence = await GetAuthenticatedExternalCashbookActualSourceAsync(
                companyId, budgetVersionId, originalSourceRecordId, ct);
            var reversalEvidence = await GetAuthenticatedExternalCashbookActualSourceAsync(
                companyId, budgetVersionId, reversalSourceRecordId, ct);
            var original = originalEvidence.Transaction;
            var originalBatch = originalEvidence.Batch;
            var reversal = reversalEvidence.Transaction;
            var reversalBatch = reversalEvidence.Batch;
            var budgetVersion = await _db.PublicSectorBudgetVersions.FirstOrDefaultAsync(x =>
                x.Id == budgetVersionId && x.CompanyId == companyId, ct);
            if (budgetVersion == null ||
                original.TransactionDate < budgetVersion.PeriodStart ||
                original.TransactionDate >= budgetVersion.PeriodEnd ||
                reversal.TransactionDate < budgetVersion.PeriodStart ||
                reversal.TransactionDate >= budgetVersion.PeriodEnd ||
                reversal.TransactionDate < original.TransactionDate)
                throw new InvalidOperationException("A source-linked cashbook reversal must occur within the same budget reporting period as its original transaction; cross-period reversal treatment requires a separately approved workflow.");

            if (original.IsReversal || !reversal.IsReversal ||
                !string.Equals(reversal.OriginalTransactionId, original.ExternalTransactionId, StringComparison.Ordinal) ||
                reversal.Debit != original.Credit || reversal.Credit != original.Debit ||
                !string.Equals(reversal.Currency, original.Currency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reversal.ExternalAccountCode, original.ExternalAccountCode, StringComparison.Ordinal) ||
                originalBatch.SourceSystemCode != reversalBatch.SourceSystemCode ||
                originalBatch.SourceLedgerIdentifier != reversalBatch.SourceLedgerIdentifier ||
                originalBatch.SourceAccountCode != reversalBatch.SourceAccountCode ||
                originalBatch.ExpectedCashSourceId != reversalBatch.ExpectedCashSourceId ||
                !string.Equals(originalBatch.Currency, reversalBatch.Currency, StringComparison.OrdinalIgnoreCase) ||
                originalBatch.CreditsIncreaseBalance != reversalBatch.CreditsIncreaseBalance ||
                string.IsNullOrWhiteSpace(originalBatch.IndependentEvidenceReference) ||
                string.IsNullOrWhiteSpace(reversalBatch.IndependentEvidenceReference) ||
                !originalBatch.IndependentlyReviewedBy.HasValue || !originalBatch.IndependentlyReviewedAt.HasValue ||
                !reversalBatch.IndependentlyReviewedBy.HasValue || !reversalBatch.IndependentlyReviewedAt.HasValue ||
                originalBatch.UploadedBy == originalBatch.IndependentlyReviewedBy ||
                reversalBatch.UploadedBy == reversalBatch.IndependentlyReviewedBy)
                throw new InvalidOperationException("The authenticated cashbook reversal row does not fully reverse the original transaction under the same independently reviewed source identity.");

            if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                x.CompanyId == companyId &&
                x.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                (x.SourceRecordId == reversal.Id || x.ReversalSourceRecordId == reversal.Id) && (!ignoreActualId.HasValue || x.Id != ignoreActualId.Value), ct))
                throw new InvalidOperationException("The cashbook reversal row has already been allocated to a budget actual.");

            return (original, originalBatch, reversal, reversalBatch);
        }

        private static string GetExternalCashbookActualSourceReference(ExternalCashbookImportedTransaction row) =>
            string.IsNullOrWhiteSpace(row.SourceDocumentReference) ? row.ExternalTransactionId : row.SourceDocumentReference;

        /// <summary>
        /// Initiates a compensating reversal for a certified cash actual. The original evidence
        /// remains immutable; the reversal is independently certified before the original is
        /// marked reversed and the compensating event affects the comparison.
        /// </summary>
        public async Task<PublicSectorBudgetExecutionActual> CreateBudgetExecutionActualReversalAsync(
            Guid companyId, Guid originalActualId, string reason, Guid actorId, Guid? externalCashbookReversalTransactionId = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 10 || reason.Trim().Length > 2000)
                throw new InvalidOperationException("A reversal reason of between 10 and 2,000 characters is required.");

            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var original = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                    x.Id == originalActualId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The original budget execution actual was not found.");

                var sourceLockKeys = new List<string>
                {
                    $"public-sector-budget-actual-source:{companyId:N}:{original.SourceKind}:{original.SourceRecordId:N}"
                };
                if (original.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    externalCashbookReversalTransactionId.HasValue)
                    sourceLockKeys.Add(
                        $"public-sector-budget-actual-source:{companyId:N}:{PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction}:{externalCashbookReversalTransactionId.Value:N}");
                foreach (var lockKey in sourceLockKeys.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
                    await _db.AcquireTransactionLockAsync(lockKey, token);
                if (original.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                {
                    var cashbookRowIds = new[] { original.SourceRecordId, externalCashbookReversalTransactionId }
                        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().OrderBy(x => x).ToArray();
                    foreach (var rowId in cashbookRowIds)
                        await _db.AcquireTransactionLockAsync(
                            $"ipsas24-cashbook-transfer-row:{companyId:N}:{rowId:N}", token);
                }
                await _db.Entry(original).ReloadAsync(token);
                if (original.ReversalOfId.HasValue || original.Status != PublicSectorBudgetActualStatus.Certified)
                    throw new InvalidOperationException("Only an unreversed, certified original actual can be reversed.");
                if (original.CreatedBy == actorId || original.CertifiedBy == actorId)
                    throw new InvalidOperationException("The original preparer or certifier cannot initiate its reversal.");
                if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == original.Id, token))
                    throw new InvalidOperationException("This actual already has a reversal. Chained or duplicate reversals are prohibited.");

                Guid? reversalSourceRecordId = null;
                if (original.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    !externalCashbookReversalTransactionId.HasValue)
                    throw new InvalidOperationException("An external cashbook actual must be reversed against its distinct authenticated source reversal row.");

                if (externalCashbookReversalTransactionId.HasValue)
                {
                    if (original.SourceKind != PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                        throw new InvalidOperationException("A cashbook reversal row can only reverse an external cashbook budget actual.");
                    var evidence = await GetAuthenticatedExternalCashbookReversalEvidenceAsync(
                        companyId, original.BudgetVersionId, original.SourceRecordId,
                        externalCashbookReversalTransactionId.Value, null, token);
                    var sourceActors = new[]
                    {
                        evidence.OriginalBatch.UploadedBy, evidence.OriginalBatch.IndependentlyReviewedBy!.Value,
                        evidence.ReversalBatch.UploadedBy, evidence.ReversalBatch.IndependentlyReviewedBy!.Value
                    };
                    if (sourceActors.Contains(actorId))
                        throw new InvalidOperationException("The cashbook uploader or independent source authenticator cannot initiate the compensating budget actual.");
                    var originalRow = evidence.Original;
                    var reversalRow = evidence.Reversal;
                    var originalReceipt = evidence.OriginalBatch.CreditsIncreaseBalance
                        ? originalRow.Credit > 0m : originalRow.Debit > 0m;
                    var reversalReceipt = evidence.ReversalBatch.CreditsIncreaseBalance
                        ? reversalRow.Credit > 0m : reversalRow.Debit > 0m;
                    if (original.SourceAmount != Math.Max(originalRow.Debit, originalRow.Credit) ||
                        !string.Equals(original.Currency, originalRow.Currency, StringComparison.OrdinalIgnoreCase) ||
                        original.SourceDate != originalRow.TransactionDate ||
                        original.SourceReference != GetExternalCashbookActualSourceReference(originalRow) ||
                        original.EventKind != (originalReceipt
                            ? PublicSectorBudgetActualEventKind.CashReceipt
                            : PublicSectorBudgetActualEventKind.CashPayment) ||
                        reversalReceipt == originalReceipt)
                        throw new InvalidOperationException("The certified original actual no longer agrees with its authenticated cashbook source row.");
                    reversalSourceRecordId = reversalRow.Id;
                }

                var reversal = new PublicSectorBudgetExecutionActual
                {
                    CompanyId = companyId,
                    FinancialYear = original.FinancialYear,
                    BudgetVersionId = original.BudgetVersionId,
                    BudgetVersionLineId = original.BudgetVersionLineId,
                    FundCentreId = original.FundCentreId,
                    GlAccountId = original.GlAccountId,
                    CostCentreId = original.CostCentreId,
                    EventKind = original.EventKind == PublicSectorBudgetActualEventKind.CashReceipt
                        ? PublicSectorBudgetActualEventKind.CashPayment
                        : PublicSectorBudgetActualEventKind.CashReceipt,
                    SourceKind = original.SourceKind,
                    SourceRecordId = original.SourceRecordId,
                    SourceReference = original.SourceReference,
                    SourceDate = original.SourceDate,
                    EffectiveDate = original.EffectiveDate,
                    Currency = original.Currency,
                    SourceAmount = original.SourceAmount,
                    Amount = original.Amount,
                    ExchangeRateToBudgetCurrency = original.ExchangeRateToBudgetCurrency,
                    ExchangeRateDate = original.ExchangeRateDate,
                    ExchangeRateSource = original.ExchangeRateSource,
                    ExchangeRateSourceReference = original.ExchangeRateSourceReference,
                    ExchangeRateIsInverse = original.ExchangeRateIsInverse,
                    ExchangeRateApprovedBy = original.ExchangeRateApprovedBy,
                    ExchangeRateApprovedAt = original.ExchangeRateApprovedAt,
                    CashFlowSection = original.CashFlowSection,
                    ReversalOfId = original.Id,
                    ReversalSourceRecordId = reversalSourceRecordId,
                    ReversalReason = reason.Trim(),
                    Status = PublicSectorBudgetActualStatus.Draft,
                    CreatedBy = actorId
                };
                _db.PublicSectorBudgetExecutionActuals.Add(reversal);
                _audit.Record(companyId, actorId, "PublicSectorBudgetExecutionActual.ReversalCreated", "PublicSector",
                    nameof(PublicSectorBudgetExecutionActual), reversal.Id, null,
                    new { OriginalActualId = original.Id, original.SourceKind, original.SourceRecordId,
                        ReversalSourceRecordId = reversal.ReversalSourceRecordId, original.Currency, original.SourceAmount, original.Amount,
                        original.ExchangeRateToBudgetCurrency, original.ExchangeRateDate,
                        original.ExchangeRateSource, original.ExchangeRateSourceReference,
                        original.ExchangeRateIsInverse, original.ExchangeRateApprovedBy,
                        original.ExchangeRateApprovedAt, Reason = reversal.ReversalReason });
                await _db.SaveChangesAsync(token);
                return reversal;
            }, ct);
        }

        public async Task<PublicSectorBudgetExecutionActual> SubmitBudgetExecutionActualAsync(
            Guid companyId, Guid actualId, Guid actorId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var actual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                    x.Id == actualId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Budget execution actual not found.");
                var sourceLockKeys = new List<string>
                {
                    $"public-sector-budget-actual-source:{companyId:N}:{actual.SourceKind}:{actual.SourceRecordId:N}"
                };
                if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    actual.ReversalSourceRecordId.HasValue)
                    sourceLockKeys.Add(
                        $"public-sector-budget-actual-source:{companyId:N}:{PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction}:{actual.ReversalSourceRecordId.Value:N}");
                foreach (var lockKey in sourceLockKeys.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
                    await _db.AcquireTransactionLockAsync(lockKey, token);
                if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                {
                    var cashbookRowIds = new[] { actual.SourceRecordId, actual.ReversalSourceRecordId }
                        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().OrderBy(x => x).ToArray();
                    foreach (var rowId in cashbookRowIds)
                        await _db.AcquireTransactionLockAsync(
                            $"ipsas24-cashbook-transfer-row:{companyId:N}:{rowId:N}", token);
                }
                await _db.Entry(actual).ReloadAsync(token);
                if (actual.Status != PublicSectorBudgetActualStatus.Draft)
                    throw new InvalidOperationException("Only a draft budget actual can be submitted for certification.");
                actual.Status = PublicSectorBudgetActualStatus.PendingCertification;
                _audit.Record(companyId, actorId, "PublicSectorBudgetExecutionActual.Submitted", "PublicSector",
                    nameof(PublicSectorBudgetExecutionActual), actual.Id,
                    new { Status = PublicSectorBudgetActualStatus.Draft },
                    new { Status = actual.Status, actual.SourceKind, actual.SourceRecordId });
                await _db.SaveChangesAsync(token);
                return actual;
            }, ct);
        }

        private async Task ValidateExternalCashbookBudgetActualReversalAsync(
            Guid companyId, PublicSectorBudgetExecutionActual originalActual,
            PublicSectorBudgetExecutionActual reversalActual, CancellationToken ct, Guid? certifierId = null)
        {
            if (!reversalActual.ReversalSourceRecordId.HasValue)
                throw new InvalidOperationException("The external cashbook reversal source link is missing.");
            var evidence = await GetAuthenticatedExternalCashbookReversalEvidenceAsync(
                companyId, originalActual.BudgetVersionId, originalActual.SourceRecordId,
                reversalActual.ReversalSourceRecordId.Value, reversalActual.Id, ct);
            var originalRow = evidence.Original;
            var reversalRow = evidence.Reversal;
            var sourceActors = new[]
            {
                evidence.OriginalBatch.UploadedBy, evidence.OriginalBatch.IndependentlyReviewedBy!.Value,
                evidence.ReversalBatch.UploadedBy, evidence.ReversalBatch.IndependentlyReviewedBy!.Value
            };
            if ((reversalActual.CreatedBy.HasValue && sourceActors.Contains(reversalActual.CreatedBy.Value)) ||
                (reversalActual.CertifiedBy.HasValue && sourceActors.Contains(reversalActual.CertifiedBy.Value)) ||
                (certifierId.HasValue && sourceActors.Contains(certifierId.Value)))
                throw new InvalidOperationException("The cashbook uploader or independent source authenticator cannot initiate or certify the compensating budget actual.");
            var originalReceipt = evidence.OriginalBatch.CreditsIncreaseBalance
                ? originalRow.Credit > 0m : originalRow.Debit > 0m;
            var reversalReceipt = evidence.ReversalBatch.CreditsIncreaseBalance
                ? reversalRow.Credit > 0m : reversalRow.Debit > 0m;
            if (originalActual.SourceAmount != Math.Max(originalRow.Debit, originalRow.Credit) ||
                reversalActual.SourceAmount != Math.Max(reversalRow.Debit, reversalRow.Credit) ||
                !string.Equals(originalActual.Currency, originalRow.Currency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reversalActual.Currency, reversalRow.Currency, StringComparison.OrdinalIgnoreCase) ||
                originalActual.SourceDate != originalRow.TransactionDate ||
                originalActual.SourceReference != GetExternalCashbookActualSourceReference(originalRow) ||
                reversalActual.SourceRecordId != originalActual.SourceRecordId ||
                reversalActual.SourceDate != originalActual.SourceDate ||
                reversalActual.EffectiveDate != originalActual.EffectiveDate ||
                reversalActual.SourceReference != originalActual.SourceReference ||
                originalActual.EventKind != (originalReceipt
                    ? PublicSectorBudgetActualEventKind.CashReceipt
                    : PublicSectorBudgetActualEventKind.CashPayment) ||
                reversalActual.EventKind != (reversalReceipt
                    ? PublicSectorBudgetActualEventKind.CashReceipt
                    : PublicSectorBudgetActualEventKind.CashPayment) ||
                originalReceipt == reversalReceipt)
                throw new InvalidOperationException("The source-linked reversal actual no longer agrees with the authenticated original and reversing cashbook rows.");
        }

        public async Task<PublicSectorBudgetExecutionActual> CertifyBudgetExecutionActualAsync(
            Guid companyId, Guid actualId, Guid certifierId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var actual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                    x.Id == actualId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Budget execution actual not found.");
                var sourceLockKeys = new List<string>
                {
                    $"public-sector-budget-actual-source:{companyId:N}:{actual.SourceKind}:{actual.SourceRecordId:N}"
                };
                if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction &&
                    actual.ReversalSourceRecordId.HasValue)
                    sourceLockKeys.Add(
                        $"public-sector-budget-actual-source:{companyId:N}:{PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction}:{actual.ReversalSourceRecordId.Value:N}");
                foreach (var lockKey in sourceLockKeys.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
                    await _db.AcquireTransactionLockAsync(lockKey, token);
                if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                {
                    var cashbookRowIds = new[] { actual.SourceRecordId, actual.ReversalSourceRecordId }
                        .Where(x => x.HasValue).Select(x => x!.Value).Distinct().OrderBy(x => x).ToArray();
                    foreach (var rowId in cashbookRowIds)
                        await _db.AcquireTransactionLockAsync(
                            $"ipsas24-cashbook-transfer-row:{companyId:N}:{rowId:N}", token);
                }
                await _db.Entry(actual).ReloadAsync(token);
                if (actual.Status != PublicSectorBudgetActualStatus.PendingCertification)
                    throw new InvalidOperationException("Only a pending budget actual can be certified.");
                if (actual.CreatedBy == certifierId)
                    throw new InvalidOperationException("The person who captured the budget actual cannot certify it.");
                PublicSectorBudgetExecutionActual? reversalOriginal = null;
                if (actual.ReversalOfId.HasValue)
                {
                    reversalOriginal = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                        x.Id == actual.ReversalOfId.Value && x.CompanyId == companyId, token);
                    if (reversalOriginal == null ||
                        reversalOriginal.Status != PublicSectorBudgetActualStatus.Certified ||
                        reversalOriginal.ReversalOfId.HasValue ||
                        reversalOriginal.CreatedBy == certifierId ||
                        reversalOriginal.CertifiedBy == certifierId ||
                        reversalOriginal.Amount != actual.Amount ||
                        reversalOriginal.SourceAmount != actual.SourceAmount ||
                        reversalOriginal.Currency != actual.Currency ||
                        reversalOriginal.ExchangeRateToBudgetCurrency != actual.ExchangeRateToBudgetCurrency ||
                        reversalOriginal.ExchangeRateDate != actual.ExchangeRateDate ||
                        reversalOriginal.ExchangeRateSource != actual.ExchangeRateSource ||
                        reversalOriginal.ExchangeRateSourceReference != actual.ExchangeRateSourceReference ||
                        reversalOriginal.ExchangeRateIsInverse != actual.ExchangeRateIsInverse ||
                        reversalOriginal.ExchangeRateApprovedBy != actual.ExchangeRateApprovedBy ||
                        reversalOriginal.ExchangeRateApprovedAt != actual.ExchangeRateApprovedAt ||
                        reversalOriginal.SourceDate != actual.SourceDate ||
                        reversalOriginal.EffectiveDate != actual.EffectiveDate ||
                        reversalOriginal.SourceReference != actual.SourceReference ||
                        reversalOriginal.CashFlowSection != actual.CashFlowSection ||
                        reversalOriginal.SourceKind != actual.SourceKind ||
                        reversalOriginal.SourceRecordId != actual.SourceRecordId ||
                        reversalOriginal.BudgetVersionId != actual.BudgetVersionId ||
                        reversalOriginal.BudgetVersionLineId != actual.BudgetVersionLineId ||
                        reversalOriginal.EventKind == actual.EventKind ||
                        string.IsNullOrWhiteSpace(actual.ReversalReason))
                        throw new InvalidOperationException("The reversal no longer matches an independently certifiable original actual.");

                    if (reversalOriginal.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
                    {
                        if (!actual.ReversalSourceRecordId.HasValue)
                            throw new InvalidOperationException("An external cashbook actual reversal must retain its distinct authenticated source reversal row.");
                        await ValidateExternalCashbookBudgetActualReversalAsync(
                            companyId, reversalOriginal, actual, token, certifierId);
                    }
                    else if (actual.ReversalSourceRecordId.HasValue)
                        throw new InvalidOperationException("A non-cashbook reversal cannot reference an external cashbook reversal row.");

                    if (await _db.PublicSectorBudgetExecutionActuals.AnyAsync(x =>
                        x.CompanyId == companyId && x.ReversalOfId == reversalOriginal.Id &&
                        x.Id != actual.Id, token))
                        throw new InvalidOperationException("The original actual already has a reversal.");
                }
                if (!actual.ReversalOfId.HasValue &&
                    actual.SourceKind is PublicSectorBudgetActualSourceKind.ArReceipt or PublicSectorBudgetActualSourceKind.ApPayment)
                {
                    var sourceAllocations = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                        x.CompanyId == companyId && x.SourceKind == actual.SourceKind &&
                        x.SourceRecordId == actual.SourceRecordId).ToListAsync(token);
                    var sourceAmount = actual.SourceKind == PublicSectorBudgetActualSourceKind.ArReceipt
                        ? await _db.ArReceipts.Where(x => x.Id == actual.SourceRecordId && x.CompanyId == companyId)
                            .Select(x => (decimal?)x.Amount).FirstOrDefaultAsync(token)
                        : await _db.ApPayments.Where(x => x.Id == actual.SourceRecordId && x.CompanyId == companyId)
                            .Select(x => (decimal?)x.Amount).FirstOrDefaultAsync(token);
                    if (!sourceAmount.HasValue || sourceAllocations.Sum(x => x.SourceAmount) != sourceAmount.Value)
                        throw new InvalidOperationException("All invoice-line allocations for this receipt/payment must be captured and reconcile exactly to the source cash amount before any allocation can be certified.");
                }
                actual.Status = PublicSectorBudgetActualStatus.Certified;
                actual.CertifiedBy = certifierId;
                actual.CertifiedAt = DateTime.UtcNow;
                _audit.Record(companyId, certifierId, "PublicSectorBudgetExecutionActual.Certified", "PublicSector",
                    nameof(PublicSectorBudgetExecutionActual), actual.Id,
                    new { Status = PublicSectorBudgetActualStatus.PendingCertification },
                    new { actual.Status, actual.CertifiedBy, actual.CertifiedAt, actual.SourceKind, actual.SourceRecordId });

                // Persist the certified compensating event first. The database guard only
                // permits the original to transition to Reversed once that certified link exists.
                if (reversalOriginal != null)
                {
                    await _db.SaveChangesAsync(token);
                    reversalOriginal.Status = PublicSectorBudgetActualStatus.Reversed;
                    _audit.Record(companyId, certifierId, "PublicSectorBudgetExecutionActual.ReversalCertified", "PublicSector",
                        nameof(PublicSectorBudgetExecutionActual), reversalOriginal.Id,
                        new { Status = PublicSectorBudgetActualStatus.Certified },
                        new { Status = PublicSectorBudgetActualStatus.Reversed, ReversalActualId = actual.Id });
                }
                await _db.SaveChangesAsync(token);
                return actual;
            }, ct);
        }

        public async Task<IReadOnlyList<PublicSectorBudgetExecutionActual>> GetBudgetExecutionActualsAsync(
            Guid companyId, int financialYear, CancellationToken ct = default)
        {
            return await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                x.CompanyId == companyId && x.FinancialYear == financialYear)
                .OrderBy(x => x.EffectiveDate).ThenBy(x => x.SourceReference).ToListAsync(ct);
        }

        private async Task<bool> HasValidBudgetActualFxProvenanceAsync(
            Guid companyId, PublicSectorBudgetExecutionActual actual, CancellationToken ct)
        {
            if (actual.SourceAmount <= 0m || actual.ExchangeRateToBudgetCurrency <= 0m ||
                decimal.Round(actual.SourceAmount * actual.ExchangeRateToBudgetCurrency, 6,
                    MidpointRounding.AwayFromZero) != actual.Amount)
                return false;

            var budgetCurrency = await _db.PublicSectorBudgetVersions.Where(x =>
                x.Id == actual.BudgetVersionId && x.CompanyId == companyId)
                .Select(x => x.Currency).FirstOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(budgetCurrency)) return false;
            budgetCurrency = budgetCurrency.Trim().ToUpperInvariant();

            if (string.Equals(actual.Currency, budgetCurrency, StringComparison.OrdinalIgnoreCase))
                return actual.ExchangeRateToBudgetCurrency == 1m &&
                    !actual.ExchangeRateIsInverse &&
                    actual.ExchangeRateDate?.Date == actual.SourceDate.Date &&
                    string.Equals(actual.ExchangeRateSource, "IDENTITY", StringComparison.Ordinal) &&
                    !string.IsNullOrWhiteSpace(actual.ExchangeRateSourceReference) &&
                    !actual.ExchangeRateApprovedBy.HasValue && !actual.ExchangeRateApprovedAt.HasValue;

            if (!actual.ExchangeRateDate.HasValue ||
                string.IsNullOrWhiteSpace(actual.ExchangeRateSource) ||
                string.IsNullOrWhiteSpace(actual.ExchangeRateSourceReference) ||
                string.Equals(actual.ExchangeRateSource, "IDENTITY", StringComparison.OrdinalIgnoreCase) ||
                actual.ExchangeRateDate.Value.Date > actual.SourceDate.Date ||
                actual.ExchangeRateDate.Value.Date < actual.SourceDate.Date.AddDays(-7))
                return false;

            var fromCurrency = actual.ExchangeRateIsInverse ? budgetCurrency : actual.Currency;
            var toCurrency = actual.ExchangeRateIsInverse ? actual.Currency : budgetCurrency;
            var rate = await _db.ExchangeRates.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId &&
                x.FromCurrency.ToUpper() == fromCurrency.ToUpper() &&
                x.ToCurrency.ToUpper() == toCurrency.ToUpper() &&
                x.RateDate.Date == actual.ExchangeRateDate.Value.Date &&
                x.RateSource == actual.ExchangeRateSource &&
                x.SourceReference == actual.ExchangeRateSourceReference &&
                x.CreatedBy.HasValue && x.ApprovedBy.HasValue && x.ApprovedAt.HasValue &&
                x.CreatedBy != x.ApprovedBy &&
                x.ApprovedBy == actual.ExchangeRateApprovedBy &&
                x.ApprovedAt == actual.ExchangeRateApprovedAt &&
                x.Rate > 0m, ct);
            if (rate == null) return false;
            var effectiveRate = actual.ExchangeRateIsInverse ? 1m / rate.Rate : rate.Rate;
            return effectiveRate == actual.ExchangeRateToBudgetCurrency;
        }



        private async Task<decimal?> CalculateWhtRemittanceBudgetAmountAsync(Guid companyId,
            BankTransaction source, Guid budgetGlAccountId, Guid budgetFundCentreId,
            Guid? budgetCostCentreId, CancellationToken ct)
        {
            if (!source.JournalEntryId.HasValue) return null;
            var whtAccountIds = await _db.TaxAccountMappings.Where(x => x.CompanyId == companyId &&
                x.Purpose == "AP-WHT-PAYABLE" && x.TaxType == TaxType.WHT &&
                !x.TaxCodeId.HasValue && x.Status == TaxConfigurationStatus.Approved)
                .Select(x => x.GlAccountId).Distinct().ToListAsync(ct);
            var whtJournalLines = await _db.JournalLines.Where(x =>
                x.JournalEntryId == source.JournalEntryId.Value && whtAccountIds.Contains(x.GlAccountId) &&
                x.Debit > x.Credit).ToListAsync(ct);
            var details = await _db.SettlementComponentAllocations.Where(x =>
                x.CompanyId == companyId && x.SettlementKind == "TX" &&
                x.SettlementAllocationId == source.Id).ToListAsync(ct);
            if (whtJournalLines.Count == 0)
            {
                if (details.Count > 0)
                    throw new InvalidOperationException("WHT remittance allocation has no matching WHT payable debit journal line.");
                return null;
            }
            if (source.Debit <= 0m || source.Credit != 0m || details.Count == 0 ||
                details.Any(x => x.ComponentKind != SettlementComponentKind.TaxComponent ||
                    !x.TaxComponentId.HasValue || x.InvoiceLineId.HasValue || x.AmountApplied <= 0m) ||
                details.Sum(x => x.AmountApplied) != source.Debit)
                throw new InvalidOperationException("WHT bank remittance must be fully allocated to posted WHT tax components.");

            var componentIds = details.Select(d => d.TaxComponentId!.Value).ToArray();
            var components = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                x.InvoiceKind == "AP" && componentIds.Contains(x.Id)).ToListAsync(ct);
            if (components.Count != details.Count || components.Any(x => x.TaxType != TaxType.WHT))
                throw new InvalidOperationException("WHT remittance allocations contain missing or non-WHT tax components.");
            var invoiceIds = components.Select(t => t.InvoiceId).Distinct().ToArray();
            var invoices = await _db.ApInvoices.Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(ct);
            if (invoices.Count != invoiceIds.Length)
                throw new InvalidOperationException("A remitted WHT component has no company AP invoice.");

            foreach (var accountGroup in details.GroupBy(d => components.Single(t => t.Id == d.TaxComponentId).GlAccountId))
            {
                var lines = whtJournalLines.Where(x => x.GlAccountId == accountGroup.Key).ToList();
                var allocated = accountGroup.Sum(x => x.AmountApplied);
                if (lines.Count != 1 || lines[0].Debit - lines[0].Credit != allocated)
                    throw new InvalidOperationException("WHT remittance component amounts do not match one exact debit journal line per payable account.");
            }
            if (whtJournalLines.Count != details.Select(d => components.Single(t => t.Id == d.TaxComponentId).GlAccountId).Distinct().Count() ||
                whtJournalLines.Sum(x => x.Debit - x.Credit) != source.Debit)
                throw new InvalidOperationException("The WHT payable journal lines do not reconcile exactly to the bank remittance.");

            decimal budgetAmount = 0m;
            foreach (var detail in details)
            {
                var component = components.Single(x => x.Id == detail.TaxComponentId);
                var invoice = invoices.Single(x => x.Id == component.InvoiceId);
                if (!invoice.FundCentreId.HasValue)
                    throw new InvalidOperationException("WHT remittance requires the originating AP invoice to retain its Fund Centre.");
                var prior = await _db.SettlementComponentAllocations.Where(x =>
                    x.CompanyId == companyId && x.SettlementKind == "TX" &&
                    x.TaxComponentId == component.Id && x.SettlementAllocationId != source.Id)
                    .SumAsync(x => (decimal?)x.AmountApplied, ct) ?? 0m;
                if (prior + details.Where(x => x.TaxComponentId == component.Id).Sum(x => x.AmountApplied) > component.Amount)
                    throw new InvalidOperationException("WHT remittances exceed the original posted WHT component balance.");
                var dimension = await ResolveSettlementComponentDimensionAsync(companyId, "TX",
                    invoice.Id, invoice.FundCentreId ?? Guid.Empty, detail, source.TransactionDate, ct);
                if (dimension.Included && dimension.GlAccountId == budgetGlAccountId &&
                    dimension.FundCentreId == budgetFundCentreId && dimension.CostCentreId == budgetCostCentreId)
                    budgetAmount += detail.AmountApplied;
            }
            return budgetAmount;
        }

        private async Task<PublicSectorTaxBudgetPolicy> GetApprovedTaxBudgetPolicyAsync(
            Guid companyId, InvoiceTaxComponent component, DateTime settlementDate, CancellationToken ct)
        {
            DateTime invoiceDate;
            if (component.InvoiceKind == "AR")
                invoiceDate = await _db.ArInvoices.Where(x => x.Id == component.InvoiceId && x.CompanyId == companyId).Select(x => x.InvoiceDate).SingleAsync(ct);
            else if (component.InvoiceKind == "AP")
                invoiceDate = await _db.ApInvoices.Where(x => x.Id == component.InvoiceId && x.CompanyId == companyId).Select(x => x.InvoiceDate).SingleAsync(ct);
            else throw new InvalidOperationException("Unknown invoice kind in tax component provenance.");

            var mapping = await _db.TaxAccountMappings.SingleOrDefaultAsync(x =>
                x.Id == component.TaxAccountMappingId && x.CompanyId == companyId &&
                x.Status == TaxConfigurationStatus.Approved && x.VersionNumber == component.MappingVersionNumber &&
                x.GlAccountId == component.GlAccountId && x.TaxType == component.TaxType &&
                x.TaxCodeId == component.TaxCodeId && x.EffectiveFrom <= invoiceDate &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > invoiceDate), ct);
            if (mapping == null)
                throw new InvalidOperationException("The invoice tax component no longer has its exact approved tax-account mapping version.");

            var policies = await _db.PublicSectorTaxBudgetPolicies.Where(x =>
                x.CompanyId == companyId && x.TaxType == component.TaxType && x.TaxCodeId == component.TaxCodeId &&
                x.Status == TaxConfigurationStatus.Approved && x.EffectiveFrom <= settlementDate &&
                (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > settlementDate)).ToListAsync(ct);
            if (policies.Count == 0)
                throw new InvalidOperationException("An approved, effective IPSAS 24 budget-treatment policy is required for each settled tax component.");
            var policy = policies.OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNumber).First();
            if (policy.Treatment == TaxBudgetTreatment.SeparateClassification &&
                (!policy.BudgetGlAccountId.HasValue || !policy.FundCentreId.HasValue ||
                 !await _db.GlAccounts.AnyAsync(x => x.Id == policy.BudgetGlAccountId.Value && x.CompanyId == companyId && x.IsActive && x.IsPostable, ct) ||
                 !await _db.FundCentres.AnyAsync(x => x.Id == policy.FundCentreId.Value && x.CompanyId == companyId, ct) ||
                 (policy.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x => x.Id == policy.CostCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))))
                throw new InvalidOperationException("The approved separate tax classification is no longer valid in this company.");
            return policy;
        }

        private async Task<(Guid GlAccountId, Guid FundCentreId, Guid? CostCentreId, bool Included)>
            ResolveSettlementComponentDimensionAsync(Guid companyId, string settlementKind, Guid invoiceId,
                Guid invoiceFundCentreId, SettlementComponentAllocation allocation, DateTime settlementDate, CancellationToken ct)
        {
            if (allocation.ComponentKind == SettlementComponentKind.InvoiceLine)
            {
                if (!allocation.InvoiceLineId.HasValue || allocation.TaxComponentId.HasValue)
                    throw new InvalidOperationException("Malformed invoice-line settlement component.");
                if (settlementKind == "AR")
                {
                    var line = await _db.ArInvoiceLines.SingleOrDefaultAsync(x => x.Id == allocation.InvoiceLineId.Value && x.ArInvoiceId == invoiceId, ct)
                        ?? throw new InvalidOperationException("AR settlement component references a line outside its invoice.");
                    return (line.GlAccountId, invoiceFundCentreId, line.CostCentreId, true);
                }
                var apLine = await _db.ApInvoiceLines.SingleOrDefaultAsync(x => x.Id == allocation.InvoiceLineId.Value && x.ApInvoiceId == invoiceId, ct)
                    ?? throw new InvalidOperationException("AP settlement component references a line outside its invoice.");
                return (apLine.GlAccountId, invoiceFundCentreId, apLine.CostCentreId, true);
            }
            if (!allocation.TaxComponentId.HasValue || allocation.InvoiceLineId.HasValue)
                throw new InvalidOperationException("Malformed tax-component settlement allocation.");
            var invoiceKind = settlementKind == "TX" ? "AP" : settlementKind;
            var component = await _db.InvoiceTaxComponents.SingleOrDefaultAsync(x =>
                x.Id == allocation.TaxComponentId.Value && x.CompanyId == companyId &&
                x.InvoiceId == invoiceId && x.InvoiceKind == invoiceKind, ct)
                ?? throw new InvalidOperationException("Settlement references a tax component outside its invoice.");
            if (settlementKind == "AP" && component.TaxType == TaxType.WHT)
                throw new InvalidOperationException("WHT is not supplier cash and must be settled using separate tax-authority payment evidence.");
            if (settlementKind == "TX" && component.TaxType != TaxType.WHT)
                throw new InvalidOperationException("Tax-authority remittance allocations must reference WHT components.");
            var policy = await GetApprovedTaxBudgetPolicyAsync(companyId, component, settlementDate, ct);
            if (policy.Treatment == TaxBudgetTreatment.ExcludeFromBudgetActual)
                return (Guid.Empty, Guid.Empty, null, false);
            if (policy.Treatment == TaxBudgetTreatment.SeparateClassification)
                return (policy.BudgetGlAccountId!.Value, policy.FundCentreId!.Value, policy.CostCentreId, true);
            if (settlementKind == "TX")
            {
                var whtInvoiceLines = await _db.ApInvoiceLines.Where(x => x.ApInvoiceId == invoiceId).ToListAsync(ct);
                if (whtInvoiceLines.Count != 1)
                    throw new InvalidOperationException("WHT IncludeInBudgetActual requires a single AP invoice line; multi-line WHT must use an approved separate classification or exclusion, not inferred proration.");
                return (whtInvoiceLines[0].GlAccountId, invoiceFundCentreId, whtInvoiceLines[0].CostCentreId, true);
            }
            if (!component.InvoiceLineId.HasValue)
                throw new InvalidOperationException("An included VAT component must retain its originating invoice line.");
            if (settlementKind == "AR")
            {
                var line = await _db.ArInvoiceLines.SingleOrDefaultAsync(x => x.Id == component.InvoiceLineId.Value && x.ArInvoiceId == invoiceId, ct)
                    ?? throw new InvalidOperationException("AR VAT component has no valid originating invoice line.");
                return (line.GlAccountId, invoiceFundCentreId, line.CostCentreId, true);
            }
            var apOrigin = await _db.ApInvoiceLines.SingleOrDefaultAsync(x => x.Id == component.InvoiceLineId.Value && x.ApInvoiceId == invoiceId, ct)
                ?? throw new InvalidOperationException("AP VAT component has no valid originating invoice line.");
            return (apOrigin.GlAccountId, invoiceFundCentreId, apOrigin.CostCentreId, true);
        }

        public async Task<bool> IsCertifiedCashActualSourceValidAsync(
            Guid companyId, PublicSectorBudgetExecutionActual actual, CancellationToken ct)
        {
            if (!await HasValidBudgetActualFxProvenanceAsync(companyId, actual, ct))
                return false;
            if (actual.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                x.Id == actual.CostCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))
                return false;
            var isReceipt = actual.EventKind == PublicSectorBudgetActualEventKind.CashReceipt;
            if (actual.EventKind != PublicSectorBudgetActualEventKind.CashReceipt &&
                actual.EventKind != PublicSectorBudgetActualEventKind.CashPayment)
                return false;
            var accountValid = await _db.GlAccounts.AnyAsync(x =>
                x.Id == actual.GlAccountId && x.CompanyId == companyId && x.IsActive &&
                x.CashFlowCategory == actual.CashFlowSection, ct);
            if (!accountValid) return false;

            if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ExternalCashbookTransaction)
            {
                try
                {
                    var evidence = await GetAuthenticatedExternalCashbookActualSourceAsync(companyId, actual.BudgetVersionId, actual.SourceRecordId, ct);
                    var row = evidence.Transaction;
                    var batch = evidence.Batch;
                    if (actual.ReversalOfId.HasValue)
                    {
                        if (!actual.ReversalSourceRecordId.HasValue) return false;
                        var originalActual = await _db.PublicSectorBudgetExecutionActuals.FirstOrDefaultAsync(x =>
                            x.Id == actual.ReversalOfId.Value && x.CompanyId == companyId, ct);
                        if (originalActual == null) return false;
                        await ValidateExternalCashbookBudgetActualReversalAsync(companyId, originalActual, actual, ct);
                    }
                    else
                    {
                        var receiptDirection = batch.CreditsIncreaseBalance ? row.Credit > 0m : row.Debit > 0m;
                        if (Math.Max(row.Debit, row.Credit) != actual.SourceAmount || receiptDirection != isReceipt ||
                            row.TransactionDate.Date != actual.SourceDate.Date || actual.EffectiveDate.Date != row.TransactionDate.Date)
                            return false;
                    }
                    var reference = GetExternalCashbookActualSourceReference(row);
                    var mappedGlCode = await _db.GlAccounts.Where(x =>
                        x.Id == actual.GlAccountId && x.CompanyId == companyId && x.IsActive)
                        .Select(x => x.Code).SingleOrDefaultAsync(ct);
                    var matchingBudgetLines = await _db.PublicSectorBudgetVersionLines.Where(x =>
                        x.CompanyId == companyId && x.BudgetVersionId == actual.BudgetVersionId &&
                        x.GlAccountId == actual.GlAccountId).Select(x => x.Id).ToListAsync(ct);
                    return Math.Max(row.Debit, row.Credit) == actual.SourceAmount &&
                        string.Equals(row.Currency, actual.Currency, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(actual.SourceReference, reference, StringComparison.Ordinal) &&
                        string.Equals(row.ExternalAccountCode, mappedGlCode, StringComparison.Ordinal) &&
                        matchingBudgetLines.Count == 1 && matchingBudgetLines[0] == actual.BudgetVersionLineId;
                }
                catch (InvalidOperationException) { return false; }
            }

            if (actual.SourceKind == PublicSectorBudgetActualSourceKind.BankTransaction)
            {
                var source = await _db.BankTransactions.FirstOrDefaultAsync(x =>
                    x.Id == actual.SourceRecordId && x.CompanyId == companyId && x.IsReconciled, ct);
                if (source == null || !source.JournalEntryId.HasValue) return false;
                var bank = await _db.BankAccounts.AnyAsync(x =>
                    x.Id == source.BankAccountId && x.CompanyId == companyId &&
                    x.Currency == actual.Currency, ct);
                if (!bank) return false;
                var posted = await _db.JournalEntries.AnyAsync(x =>
                    x.Id == source.JournalEntryId.Value && x.CompanyId == companyId &&
                    x.Status == JournalStatus.Posted, ct);
                if (!posted) return false;
                var whtAmount = await CalculateWhtRemittanceBudgetAmountAsync(companyId, source,
                    actual.GlAccountId, actual.FundCentreId, actual.CostCentreId, ct);
                var bankReference = string.IsNullOrWhiteSpace(source.Reference) ? source.Id.ToString("N") : source.Reference!;
                if (whtAmount.HasValue)
                    return !isReceipt && source.Debit > 0m && source.Credit == 0m &&
                        whtAmount.Value == actual.SourceAmount &&
                        source.TransactionDate.Date == actual.SourceDate.Date &&
                        actual.EffectiveDate.Date == source.TransactionDate.Date &&
                        string.Equals(actual.SourceReference, bankReference, StringComparison.Ordinal);
                if (isReceipt
                    ? source.Credit != actual.SourceAmount || source.Debit != 0m
                    : source.Debit != actual.SourceAmount || source.Credit != 0m) return false;
                var mappedLines = _db.JournalLines.Where(x =>
                    x.JournalEntryId == source.JournalEntryId.Value && x.GlAccountId == actual.GlAccountId &&
                    x.FundCentreId == actual.FundCentreId && x.CostCentreId == actual.CostCentreId);
                var mapped = await mappedLines.SumAsync(x =>
                    isReceipt ? x.Credit - x.Debit : x.Debit - x.Credit, ct);
                var mappedBase = await mappedLines.SumAsync(x =>
                    isReceipt ? x.BaseCredit - x.BaseDebit : x.BaseDebit - x.BaseCredit, ct);
                return mapped == actual.SourceAmount && mappedBase == actual.Amount &&
                    source.TransactionDate.Date == actual.SourceDate.Date &&
                    actual.EffectiveDate.Date == source.TransactionDate.Date &&
                    string.Equals(actual.SourceReference, bankReference, StringComparison.Ordinal);
            }

            if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ArReceipt && isReceipt)
            {
                var receipt = await _db.ArReceipts.FirstOrDefaultAsync(x =>
                    x.Id == actual.SourceRecordId && x.CompanyId == companyId, ct);
                if (receipt == null || !receipt.JournalEntryId.HasValue ||
                    receipt.Currency != actual.Currency || receipt.ReceiptDate.Date != actual.SourceDate.Date ||
                    actual.EffectiveDate.Date != receipt.ReceiptDate.Date) return false;
                var allocations = await _db.ArReceiptAllocations.Where(x => x.ArReceiptId == receipt.Id).ToListAsync(ct);
                if (allocations.Count == 0 || allocations.Any(x => x.AmountApplied <= 0m) ||
                    allocations.Sum(x => x.AmountApplied) != receipt.Amount) return false;
                var invoiceIds = allocations.Select(x => x.ArInvoiceId).Distinct().ToArray();
                var invoices = await _db.ArInvoices.Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(ct);
                if (invoices.Count != invoiceIds.Length) return false;
                decimal expectedAllocation = 0m;
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(x => x.Id == allocation.ArInvoiceId);
                    if (invoice.CustomerId != receipt.CustomerId ||
                        (invoice.Status != InvoiceStatus.Paid && invoice.Status != InvoiceStatus.Partial) ||
                        !invoice.FundCentreId.HasValue || invoice.Currency != receipt.Currency ||
                        invoice.Total < allocation.AmountApplied || invoice.Outstanding < 0m ||
                        (invoice.Status == InvoiceStatus.Paid && invoice.Outstanding > 0.000001m) ||
                        (invoice.Status == InvoiceStatus.Partial && invoice.Outstanding <= 0m) ||
                        !invoice.JournalEntryId.HasValue) return false;
                    var invoiceLines = await _db.ArInvoiceLines.Where(x => x.ArInvoiceId == invoice.Id).ToListAsync(ct);
                    var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                        x.InvoiceKind == "AR" && x.InvoiceId == invoice.Id).ToListAsync(ct);
                    if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineTotal) != invoice.Total ||
                        taxComponents.Sum(x => x.Amount) != invoice.VatAmount) return false;
                    foreach (var taxGroup in taxComponents.GroupBy(x => x.JournalLineId))
                    {
                        var journalTax = await _db.JournalLines.SingleOrDefaultAsync(x =>
                            x.Id == taxGroup.Key && x.JournalEntryId == invoice.JournalEntryId.Value &&
                            x.TaxCodeId == taxGroup.First().TaxCodeId && x.GlAccountId == taxGroup.First().GlAccountId, ct);
                        if (journalTax == null || journalTax.Credit - journalTax.Debit != taxGroup.Sum(x => x.Amount)) return false;
                    }
                    var details = await _db.SettlementComponentAllocations.Where(x =>
                        x.CompanyId == companyId && x.SettlementKind == "AR" &&
                        x.SettlementAllocationId == allocation.Id && x.InvoiceId == invoice.Id).ToListAsync(ct);
                    if (details.Count == 0 || details.Sum(x => x.AmountApplied) != allocation.AmountApplied) return false;
                    foreach (var detail in details)
                    {
                        var dimension = await ResolveSettlementComponentDimensionAsync(companyId, "AR",
                            invoice.Id, invoice.FundCentreId.Value, detail, receipt.ReceiptDate, ct);
                        if (!dimension.Included) continue;
                        if (detail.ComponentKind == SettlementComponentKind.InvoiceLine)
                        {
                            var postedRevenue = await _db.JournalLines.Where(x =>
                                x.JournalEntryId == invoice.JournalEntryId.Value && x.GlAccountId == dimension.GlAccountId &&
                                x.FundCentreId == dimension.FundCentreId && x.CostCentreId == dimension.CostCentreId)
                                .SumAsync(x => x.Credit - x.Debit, ct);
                            var expectedRevenue = invoiceLines.Where(x => x.GlAccountId == dimension.GlAccountId &&
                                x.CostCentreId == dimension.CostCentreId).Sum(x => x.LineSubtotal);
                            if (postedRevenue != expectedRevenue) return false;
                        }
                        if (dimension.GlAccountId == actual.GlAccountId &&
                            dimension.FundCentreId == actual.FundCentreId &&
                            dimension.CostCentreId == actual.CostCentreId)
                            expectedAllocation += detail.AmountApplied;
                    }
                }
                if (expectedAllocation != actual.SourceAmount) return false;
                var receiptBankCandidates = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.Currency == actual.Currency &&
                    _db.JournalLines.Any(j => j.JournalEntryId == receipt.JournalEntryId.Value &&
                        j.GlAccountId == x.GlAccountId && j.Debit - j.Credit == receipt.Amount)).ToListAsync(ct);
                var bank = receiptBankCandidates.Count == 1 ? receiptBankCandidates[0] : null;
                if (bank == null) return false;
                var receiptPosted = await _db.JournalEntries.AnyAsync(x =>
                    x.Id == receipt.JournalEntryId.Value && x.CompanyId == companyId && x.Status == JournalStatus.Posted, ct);
                if (!receiptPosted) return false;
                var bankLeg = await _db.JournalLines.Where(x =>
                    x.JournalEntryId == receipt.JournalEntryId.Value && x.GlAccountId == bank.GlAccountId)
                    .SumAsync(x => x.Debit - x.Credit, ct);
                var receiptReference = string.IsNullOrWhiteSpace(receipt.ReceiptNo) ? receipt.Id.ToString("N") : receipt.ReceiptNo;
                return bankLeg == receipt.Amount &&
                    string.Equals(actual.SourceReference, receiptReference, StringComparison.Ordinal);
            }

            if (actual.SourceKind == PublicSectorBudgetActualSourceKind.ApPayment && !isReceipt)
            {
                var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                    x.Id == actual.SourceRecordId && x.CompanyId == companyId, ct);
                if (payment == null || !payment.JournalEntryId.HasValue ||
                    payment.Currency != actual.Currency || payment.PaymentDate.Date != actual.SourceDate.Date ||
                    actual.EffectiveDate.Date != payment.PaymentDate.Date ||
                    !payment.PreparedBy.HasValue || !payment.AuthorisedBy.HasValue ||
                    payment.PreparedBy == payment.AuthorisedBy || !payment.AuthorisedAt.HasValue) return false;
                var allocations = await _db.ApPaymentAllocations.Where(x => x.ApPaymentId == payment.Id).ToListAsync(ct);
                if (allocations.Count == 0 || allocations.Any(x => x.AmountApplied <= 0m) ||
                    allocations.Sum(x => x.AmountApplied) != payment.Amount) return false;
                var invoiceIds = allocations.Select(x => x.ApInvoiceId).Distinct().ToArray();
                var invoices = await _db.ApInvoices.Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(ct);
                if (invoices.Count != invoiceIds.Length) return false;
                decimal expectedAllocation = 0m;
                foreach (var allocation in allocations)
                {
                    var invoice = invoices.Single(x => x.Id == allocation.ApInvoiceId);
                    if (invoice.SupplierId != payment.SupplierId ||
                        (invoice.Status != InvoiceStatus.Paid && invoice.Status != InvoiceStatus.Partial) ||
                        !invoice.FundCentreId.HasValue || invoice.Currency != payment.Currency ||
                        invoice.Total - invoice.WhtAmount < allocation.AmountApplied || invoice.Outstanding < 0m ||
                        (invoice.Status == InvoiceStatus.Paid && invoice.Outstanding > 0.000001m) ||
                        (invoice.Status == InvoiceStatus.Partial && invoice.Outstanding <= 0m) ||
                        !invoice.JournalEntryId.HasValue) return false;
                    var invoiceLines = await _db.ApInvoiceLines.Where(x => x.ApInvoiceId == invoice.Id).ToListAsync(ct);
                    var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                        x.InvoiceKind == "AP" && x.InvoiceId == invoice.Id).ToListAsync(ct);
                    if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineTotal) != invoice.Total ||
                        taxComponents.Where(x => x.TaxType == TaxType.VAT).Sum(x => x.Amount) != invoice.VatAmount ||
                        taxComponents.Where(x => x.TaxType == TaxType.WHT).Sum(x => x.Amount) != invoice.WhtAmount) return false;
                    foreach (var taxGroup in taxComponents.GroupBy(x => x.JournalLineId))
                    {
                        var journalTax = await _db.JournalLines.SingleOrDefaultAsync(x =>
                            x.Id == taxGroup.Key && x.JournalEntryId == invoice.JournalEntryId.Value &&
                            x.GlAccountId == taxGroup.First().GlAccountId, ct);
                        var postedTax = journalTax == null ? 0m : taxGroup.First().TaxType == TaxType.WHT
                            ? journalTax.Credit - journalTax.Debit : journalTax.Debit - journalTax.Credit;
                        if (journalTax == null || postedTax != taxGroup.Sum(x => x.Amount)) return false;
                    }
                    foreach (var whtComponent in taxComponents.Where(x => x.TaxType == TaxType.WHT))
                    {
                        try { await GetApprovedTaxBudgetPolicyAsync(companyId, whtComponent, payment.PaymentDate, ct); }
                        catch (InvalidOperationException) { return false; }
                    }
                    var details = await _db.SettlementComponentAllocations.Where(x =>
                        x.CompanyId == companyId && x.SettlementKind == "AP" &&
                        x.SettlementAllocationId == allocation.Id && x.InvoiceId == invoice.Id).ToListAsync(ct);
                    if (details.Count == 0 || details.Sum(x => x.AmountApplied) != allocation.AmountApplied) return false;
                    foreach (var detail in details)
                    {
                        var dimension = await ResolveSettlementComponentDimensionAsync(companyId, "AP",
                            invoice.Id, invoice.FundCentreId.Value, detail, payment.PaymentDate, ct);
                        if (!dimension.Included) continue;
                        if (detail.ComponentKind == SettlementComponentKind.InvoiceLine)
                        {
                            var postedExpense = await _db.JournalLines.Where(x =>
                                x.JournalEntryId == invoice.JournalEntryId.Value && x.GlAccountId == dimension.GlAccountId &&
                                x.FundCentreId == dimension.FundCentreId && x.CostCentreId == dimension.CostCentreId)
                                .SumAsync(x => x.Debit - x.Credit, ct);
                            var expectedExpense = invoiceLines.Where(x => x.GlAccountId == dimension.GlAccountId &&
                                x.CostCentreId == dimension.CostCentreId).Sum(x => x.LineSubtotal);
                            if (postedExpense != expectedExpense) return false;
                        }
                        if (dimension.GlAccountId == actual.GlAccountId &&
                            dimension.FundCentreId == actual.FundCentreId &&
                            dimension.CostCentreId == actual.CostCentreId)
                            expectedAllocation += detail.AmountApplied;
                    }
                }
                if (expectedAllocation != actual.SourceAmount) return false;
                var paymentBankCandidates = await _db.BankAccounts.Where(x =>
                    x.CompanyId == companyId && x.Currency == actual.Currency &&
                    _db.JournalLines.Any(j => j.JournalEntryId == payment.JournalEntryId.Value &&
                        j.GlAccountId == x.GlAccountId && j.Credit - j.Debit == payment.Amount)).ToListAsync(ct);
                var bank = paymentBankCandidates.Count == 1 ? paymentBankCandidates[0] : null;
                if (bank == null) return false;
                var paymentPosted = await _db.JournalEntries.AnyAsync(x =>
                    x.Id == payment.JournalEntryId.Value && x.CompanyId == companyId && x.Status == JournalStatus.Posted, ct);
                if (!paymentPosted) return false;
                var bankLeg = await _db.JournalLines.Where(x =>
                    x.JournalEntryId == payment.JournalEntryId.Value && x.GlAccountId == bank.GlAccountId)
                    .SumAsync(x => x.Credit - x.Debit, ct);
                var paymentReference = string.IsNullOrWhiteSpace(payment.PaymentNo) ? payment.Id.ToString("N") : payment.PaymentNo;
                return bankLeg == payment.Amount &&
                    string.Equals(actual.SourceReference, paymentReference, StringComparison.Ordinal);
            }

            return false;
        }
    }
}
