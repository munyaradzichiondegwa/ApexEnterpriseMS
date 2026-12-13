using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ApexERP.Infrastructure.Data
{
    /// <summary>
    /// Central EF Core context. Multi-tenancy is enforced with two layers of global query filters:
    /// CurrentTenantId scopes customer organisations and legal companies; CurrentCompanyId scopes
    /// company-owned business records. Both identities are resolved from the signed access token.
    ///
    /// The filters FAIL CLOSED when either required identity is missing. Code that legitimately
    /// operates across companies must use IgnoreQueryFilters() with explicit company predicates and
    /// a narrowly scoped CrossTenantScope or SystemAccessScope when PostgreSQL RLS is enabled.
    /// IgnoreQueryFilters() alone never bypasses database-level RLS.
    /// </summary>
    public class ApexErpDbContext : DbContext
    {
        /// <summary>Resolved once per request from the authenticated user's JWT claims.</summary>
        public Guid? CurrentCompanyId { get; set; }

        /// <summary>Customer organisation (tenant) resolved from the signed access token.</summary>
        public Guid? CurrentTenantId { get; set; }

        /// <summary>The signed-in user for this request (from the JWT "sub" claim). Used to stamp
        /// CreatedBy/UpdatedBy on every saved row, which segregation-of-duties checks rely on.</summary>
        public Guid? CurrentUserId { get; set; }

        /// <summary>Client IP of the current request (set by the tenant middleware). Audit rows use it when no
        /// address is passed explicitly, so every audited action records where it came from (spec 12.2).</summary>
        public string? CurrentIpAddress { get; set; }

        /// <summary>True only inside a <see cref="CrossTenantScope"/>: the code deliberately reads across companies (group consolidation,
        /// inter-company postings). With row-level security enabled this is what lets the database allow it.</summary>
        public bool AllowCrossTenant { get; set; }

        /// <summary>True only inside an explicitly named platform/system operation (authentication, tenant resolution,
        /// webhook verification, or background-job discovery). A missing company identity alone never grants RLS bypass.</summary>
        internal bool AllowSystemAccess { get; set; }

        internal string? SystemAccessReason { get; set; }

        public ApexErpDbContext(DbContextOptions<ApexErpDbContext> options) : base(options) { }

        // Core / tenancy
        public DbSet<CustomerOrganisation> CustomerOrganisations => Set<CustomerOrganisation>();
        public DbSet<Company> Companies => Set<Company>();
        public DbSet<Role> Roles => Set<Role>();
        public DbSet<User> Users => Set<User>();
        public DbSet<AuditLogEntry> AuditLogs => Set<AuditLogEntry>();
        public DbSet<WorkflowRequest> WorkflowRequests => Set<WorkflowRequest>();
        public DbSet<WorkflowApproval> WorkflowApprovals => Set<WorkflowApproval>();
        public DbSet<ApprovalChain> ApprovalChains => Set<ApprovalChain>();
        public DbSet<ApprovalChainTier> ApprovalChainTiers => Set<ApprovalChainTier>();

        // Financial / GL
        public DbSet<GlAccount> GlAccounts => Set<GlAccount>();
        public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
        public DbSet<CostCentre> CostCentres => Set<CostCentre>();
        public DbSet<Segment> Segments => Set<Segment>();
        public DbSet<StatisticalAccount> StatisticalAccounts => Set<StatisticalAccount>();
        public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
        public DbSet<JournalLine> JournalLines => Set<JournalLine>();
        public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
        public DbSet<TaxCode> TaxCodes => Set<TaxCode>();
        public DbSet<TaxAccountMapping> TaxAccountMappings => Set<TaxAccountMapping>();
        public DbSet<InvoiceTaxComponent> InvoiceTaxComponents => Set<InvoiceTaxComponent>();
        public DbSet<PayeTaxBand> PayeTaxBands => Set<PayeTaxBand>();
        public DbSet<DividendDeclaration> DividendDeclarations => Set<DividendDeclaration>();
        public DbSet<FinancialStatementNote> FinancialStatementNotes => Set<FinancialStatementNote>();

        // AR / AP / Cash
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<ArInvoice> ArInvoices => Set<ArInvoice>();
        public DbSet<ArInvoiceLine> ArInvoiceLines => Set<ArInvoiceLine>();
        public DbSet<ArReceipt> ArReceipts => Set<ArReceipt>();
        public DbSet<ArReceiptAllocation> ArReceiptAllocations => Set<ArReceiptAllocation>();
        public DbSet<Supplier> Suppliers => Set<Supplier>();
        public DbSet<ApInvoice> ApInvoices => Set<ApInvoice>();
        public DbSet<ApInvoiceLine> ApInvoiceLines => Set<ApInvoiceLine>();
        public DbSet<ApPayment> ApPayments => Set<ApPayment>();
        public DbSet<ZimbabweDswtWithholdingRecord> ZimbabweDswtWithholdingRecords => Set<ZimbabweDswtWithholdingRecord>();
        public DbSet<ZimbabweDswtFiling> ZimbabweDswtFilings => Set<ZimbabweDswtFiling>();
        public DbSet<ZimbabweElectronicCommerceOperator> ZimbabweElectronicCommerceOperators => Set<ZimbabweElectronicCommerceOperator>();
        public DbSet<ZimbabweElectronicCommerceRevenueRecord> ZimbabweElectronicCommerceRevenueRecords => Set<ZimbabweElectronicCommerceRevenueRecord>();
        public DbSet<ZimbabweElectronicCommerceFiling> ZimbabweElectronicCommerceFilings => Set<ZimbabweElectronicCommerceFiling>();
        public DbSet<ApPaymentAllocation> ApPaymentAllocations => Set<ApPaymentAllocation>();
        public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
        public DbSet<BankTransaction> BankTransactions => Set<BankTransaction>();

        // Inventory / Fixed Assets
        public DbSet<Warehouse> Warehouses => Set<Warehouse>();
        public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
        public DbSet<InventoryCostLayer> InventoryCostLayers => Set<InventoryCostLayer>();
        public DbSet<InventoryMovement> InventoryMovements => Set<InventoryMovement>();
        public DbSet<AssetCategory> AssetCategories => Set<AssetCategory>();
        public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
        public DbSet<DepreciationEntry> DepreciationEntries => Set<DepreciationEntry>();

        // HR / Payroll
        public DbSet<Department> Departments => Set<Department>();
        public DbSet<Employee> Employees => Set<Employee>();
        public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
        public DbSet<PayrollLine> PayrollLines => Set<PayrollLine>();
        public DbSet<LeaveRequest> LeaveRequests => Set<LeaveRequest>();

        // Supply Chain
        public DbSet<Vendor> Vendors => Set<Vendor>();
        public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
        public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
        public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
        public DbSet<GoodsReceiptLine> GoodsReceiptLines => Set<GoodsReceiptLine>();

        // CRM & Sales
        public DbSet<CrmLead> CrmLeads => Set<CrmLead>();
        public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
        public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();

        // Manufacturing
        public DbSet<BomHeader> BomHeaders => Set<BomHeader>();
        public DbSet<BomLine> BomLines => Set<BomLine>();
        public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();

        // Projects
        public DbSet<Project> Projects => Set<Project>();
        public DbSet<ProjectTask> ProjectTasks => Set<ProjectTask>();
        public DbSet<Timesheet> Timesheets => Set<Timesheet>();

        // FDMS fiscalisation
        public DbSet<FdmsSubmission> FdmsSubmissions => Set<FdmsSubmission>();

        // Group / Inter-Company / Consolidation
        public DbSet<InterCompanyRule> InterCompanyRules => Set<InterCompanyRule>();
        public DbSet<IntercompanyTransaction> IntercompanyTransactions => Set<IntercompanyTransaction>();
        public DbSet<NettingBatch> NettingBatches => Set<NettingBatch>();

        // Controls: visible exception queue (failed inter-company mirrors, etc.)
        public DbSet<ExceptionItem> ExceptionItems => Set<ExceptionItem>();

        // ---- Controls, automation and integrations (APEXERP spec) ----
        public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
        public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
        public DbSet<MfaRecoveryCode> MfaRecoveryCodes => Set<MfaRecoveryCode>();
        public DbSet<CompanySetting> CompanySettings => Set<CompanySetting>();
        public DbSet<SoDConflictRule> SoDConflictRules => Set<SoDConflictRule>();
        public DbSet<ApprovalDelegation> ApprovalDelegations => Set<ApprovalDelegation>();
        public DbSet<ApprovalMatrixTier> ApprovalMatrixTiers => Set<ApprovalMatrixTier>();
        public DbSet<MaterialityConfiguration> MaterialityConfigurations => Set<MaterialityConfiguration>();
        public DbSet<ControlException> ControlExceptions => Set<ControlException>();
        public DbSet<AccountingPolicyVersion> AccountingPolicyVersions => Set<AccountingPolicyVersion>();
        public DbSet<AccrualSchedule> AccrualSchedules => Set<AccrualSchedule>();
        public DbSet<PrepaymentSchedule> PrepaymentSchedules => Set<PrepaymentSchedule>();
        public DbSet<PrepaymentScheduleLine> PrepaymentScheduleLines => Set<PrepaymentScheduleLine>();
        public DbSet<RevenueContract> RevenueContracts => Set<RevenueContract>();
        public DbSet<PerformanceObligation> PerformanceObligations => Set<PerformanceObligation>();
        public DbSet<RevenueScheduleLine> RevenueScheduleLines => Set<RevenueScheduleLine>();
        public DbSet<ImpairmentAssessment> ImpairmentAssessments => Set<ImpairmentAssessment>();
        public DbSet<InventoryNrvAssessment> InventoryNrvAssessments => Set<InventoryNrvAssessment>();
        public DbSet<EclLossRate> EclLossRates => Set<EclLossRate>();
        public DbSet<EclProvisionRun> EclProvisionRuns => Set<EclProvisionRun>();
        public DbSet<CreditLimitOverride> CreditLimitOverrides => Set<CreditLimitOverride>();
        public DbSet<ArCreditNote> ArCreditNotes => Set<ArCreditNote>();
        public DbSet<ApPaymentRun> ApPaymentRuns => Set<ApPaymentRun>();
        public DbSet<ApPaymentRunItem> ApPaymentRunItems => Set<ApPaymentRunItem>();
        public DbSet<SupplierBankChange> SupplierBankChanges => Set<SupplierBankChange>();
        public DbSet<BankReconciliation> BankReconciliations => Set<BankReconciliation>();
        public DbSet<PettyCashFund> PettyCashFunds => Set<PettyCashFund>();
        public DbSet<PettyCashVoucher> PettyCashVouchers => Set<PettyCashVoucher>();
        public DbSet<ReconciliationRun> ReconciliationRuns => Set<ReconciliationRun>();
        public DbSet<PeriodCloseTask> PeriodCloseTasks => Set<PeriodCloseTask>();
        public DbSet<AuditEvidenceReference> AuditEvidenceReferences => Set<AuditEvidenceReference>();
        public DbSet<ControlTestResult> ControlTestResults => Set<ControlTestResult>();
        public DbSet<JobExecution> JobExecutions => Set<JobExecution>();
        public DbSet<StatutoryRate> StatutoryRates => Set<StatutoryRate>();
        public DbSet<IntegrationEndpoint> IntegrationEndpoints => Set<IntegrationEndpoint>();
        public DbSet<IntegrationMessage> IntegrationMessages => Set<IntegrationMessage>();

        // Public Sector & Government
        public DbSet<FundCentre> FundCentres => Set<FundCentre>();
        public DbSet<PublicSectorBudgetAllocation> PublicSectorBudgetAllocations => Set<PublicSectorBudgetAllocation>();
        public DbSet<PublicSectorBudgetVersion> PublicSectorBudgetVersions => Set<PublicSectorBudgetVersion>();
        public DbSet<PublicSectorBudgetVersionLine> PublicSectorBudgetVersionLines => Set<PublicSectorBudgetVersionLine>();
        public DbSet<PublicSectorBudgetReconciliation> PublicSectorBudgetReconciliations => Set<PublicSectorBudgetReconciliation>();
        public DbSet<PublicSectorBudgetExecutionActual> PublicSectorBudgetExecutionActuals => Set<PublicSectorBudgetExecutionActual>();
        public DbSet<PublicSectorCashPeriodAttestation> PublicSectorCashPeriodAttestations => Set<PublicSectorCashPeriodAttestation>();
        public DbSet<PublicSectorExpectedCashSource> PublicSectorExpectedCashSources => Set<PublicSectorExpectedCashSource>();
        public DbSet<PublicSectorCashSourceSubmission> PublicSectorCashSourceSubmissions => Set<PublicSectorCashSourceSubmission>();
        public DbSet<PublicSectorCashSourceReconciliationLine> PublicSectorCashSourceReconciliationLines => Set<PublicSectorCashSourceReconciliationLine>();
        public DbSet<PublicSectorExpectedCashSourceRegisterAttestation> PublicSectorExpectedCashSourceRegisterAttestations => Set<PublicSectorExpectedCashSourceRegisterAttestation>();
        public DbSet<PublicSectorBudgetVarianceExplanation> PublicSectorBudgetVarianceExplanations => Set<PublicSectorBudgetVarianceExplanation>();
        public DbSet<PublicSectorTaxBudgetPolicy> PublicSectorTaxBudgetPolicies => Set<PublicSectorTaxBudgetPolicy>();
        public DbSet<SettlementComponentAllocation> SettlementComponentAllocations => Set<SettlementComponentAllocation>();
        public DbSet<Commitment> Commitments => Set<Commitment>();
        public DbSet<CommitmentLedgerEntry> CommitmentLedgerEntries => Set<CommitmentLedgerEntry>();
        public DbSet<ModifiedCashRecognitionPolicy> ModifiedCashRecognitionPolicies => Set<ModifiedCashRecognitionPolicy>();
        public DbSet<ModifiedCashRecognitionMapping> ModifiedCashRecognitionMappings => Set<ModifiedCashRecognitionMapping>();
        public DbSet<ModifiedCashRecognitionLedgerEvent> ModifiedCashRecognitionLedgerEvents => Set<ModifiedCashRecognitionLedgerEvent>();
        public DbSet<PublicSectorGoodsReceiptAcceptance> PublicSectorGoodsReceiptAcceptances => Set<PublicSectorGoodsReceiptAcceptance>();
        public DbSet<BankStatementImportBatch> BankStatementImportBatches => Set<BankStatementImportBatch>();
        public DbSet<BankStatementImportedTransaction> BankStatementImportedTransactions => Set<BankStatementImportedTransaction>();
        public DbSet<ExternalCashbookImportBatch> ExternalCashbookImportBatches => Set<ExternalCashbookImportBatch>();
        public DbSet<ExternalCashbookImportedTransaction> ExternalCashbookImportedTransactions => Set<ExternalCashbookImportedTransaction>();
        public DbSet<ExternalCashbookTransferPair> ExternalCashbookTransferPairs => Set<ExternalCashbookTransferPair>();
        public DbSet<TenderNotice> TenderNotices => Set<TenderNotice>();
        public DbSet<TenderBid> TenderBids => Set<TenderBid>();
        public DbSet<ProcurementLifecycleEvent> ProcurementLifecycleEvents => Set<ProcurementLifecycleEvent>();
        public DbSet<AssetVerificationBatch> AssetVerificationBatches => Set<AssetVerificationBatch>();
        public DbSet<AssetVerificationScan> AssetVerificationScans => Set<AssetVerificationScan>();
        public DbSet<AssetRevaluation> AssetRevaluations => Set<AssetRevaluation>();

        // Grants, Donors & NGO
        public DbSet<Grant> Grants => Set<Grant>();
        public DbSet<GrantBudgetLine> GrantBudgetLines => Set<GrantBudgetLine>();
        public DbSet<SubAward> SubAwards => Set<SubAward>();
        public DbSet<SubAwardDisbursement> SubAwardDisbursements => Set<SubAwardDisbursement>();
        public DbSet<Beneficiary> Beneficiaries => Set<Beneficiary>();
        public DbSet<Distribution> Distributions => Set<Distribution>();
        public DbSet<GrantCloseoutChecklist> GrantCloseoutChecklists => Set<GrantCloseoutChecklist>();

        // Enterprise platform: tenant operations and platform control-plane records.
        public DbSet<OrganisationalBranch> OrganisationalBranches => Set<OrganisationalBranch>();
        public DbSet<CompanyMembership> CompanyMemberships => Set<CompanyMembership>();
        public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();
        public DbSet<TenantSubscription> TenantSubscriptions => Set<TenantSubscription>();
        public DbSet<JurisdictionProfile> JurisdictionProfiles => Set<JurisdictionProfile>();
        public DbSet<TenantJurisdiction> TenantJurisdictions => Set<TenantJurisdiction>();
        public DbSet<DeploymentProfile> DeploymentProfiles => Set<DeploymentProfile>();
        public DbSet<TenantOnboarding> TenantOnboardings => Set<TenantOnboarding>();
        public DbSet<TenantAdministratorInvitation> TenantAdministratorInvitations => Set<TenantAdministratorInvitation>();
        public DbSet<CompanyUserInvitation> CompanyUserInvitations => Set<CompanyUserInvitation>();
        public DbSet<PlatformAuditEvent> PlatformAuditEvents => Set<PlatformAuditEvent>();
        public DbSet<TenantSupportGrant> TenantSupportGrants => Set<TenantSupportGrant>();
        public DbSet<TenantOperationalCheck> TenantOperationalChecks => Set<TenantOperationalCheck>();
        public DbSet<TenantLifecycleJob> TenantLifecycleJobs => Set<TenantLifecycleJob>();
        public DbSet<TenantSlaPolicy> TenantSlaPolicies => Set<TenantSlaPolicy>();
        public DbSet<TenantSlaIncident> TenantSlaIncidents => Set<TenantSlaIncident>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Customer organisation (tenant) owns one or more legal entities (companies).
            // Restrict delete so tenant removal cannot cascade into accounting records.
            modelBuilder.Entity<CustomerOrganisation>()
                .HasMany(t => t.Companies)
                .WithOne(c => c.Tenant)
                .HasForeignKey(c => c.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CustomerOrganisation>()
                .HasIndex(t => t.RegistrationNumber);
            modelBuilder.Entity<Company>()
                .HasIndex(c => c.TenantId);
            modelBuilder.Entity<CustomerOrganisation>()
                .HasQueryFilter(t => CurrentTenantId != null && t.Id == CurrentTenantId);
            modelBuilder.Entity<Company>()
                .HasQueryFilter(c => CurrentTenantId != null && c.TenantId == CurrentTenantId);

            // Enterprise platform constraints. Platform catalogue/audit rows are deliberately
            // outside tenant query filters and must only be exposed through platform-admin policies.
            modelBuilder.Entity<OrganisationalBranch>().HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
            modelBuilder.Entity<Department>().Property(x => x.IsActive).HasDefaultValue(true);
            modelBuilder.Entity<Department>().HasIndex(x => new { x.CompanyId, x.BranchId });
            modelBuilder.Entity<CostCentre>().HasIndex(x => new { x.CompanyId, x.BranchId });
            modelBuilder.Entity<CompanyMembership>().HasIndex(x => new { x.CompanyId, x.UserId }).IsUnique();
            modelBuilder.Entity<CompanyMembership>().HasIndex(x => new { x.UserId, x.IsActive });
            modelBuilder.Entity<SubscriptionPlan>().HasIndex(x => x.Code).IsUnique();
            modelBuilder.Entity<TenantSubscription>().HasIndex(x => new { x.TenantId, x.Status });
            modelBuilder.Entity<DeploymentProfile>().HasIndex(x => x.Code).IsUnique();
            modelBuilder.Entity<JurisdictionProfile>().HasIndex(x => x.CountryCode).IsUnique();
            modelBuilder.Entity<TenantJurisdiction>().HasIndex(x => new { x.TenantId, x.CompanyId, x.CountryCode }).IsUnique();
            modelBuilder.Entity<TenantOnboarding>().HasIndex(x => x.TenantId).IsUnique();
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.TokenHash).IsUnique();
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.TokenHash).IsUnique();
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => new { x.TenantId, x.Email, x.AcceptedAt });
            modelBuilder.Entity<TenantSupportGrant>().HasIndex(x => new { x.TenantId, x.Status, x.ExpiresAt });
            modelBuilder.Entity<TenantOperationalCheck>().HasIndex(x => new { x.TenantId, x.CheckCode, x.CheckedAt });
            modelBuilder.Entity<TenantLifecycleJob>().HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt });
            modelBuilder.Entity<TenantSlaPolicy>().HasIndex(x => x.TenantId).IsUnique();
            modelBuilder.Entity<TenantSlaIncident>().HasIndex(x => new { x.TenantId, x.IncidentNumber }).IsUnique();
            modelBuilder.Entity<TenantSlaIncident>().HasIndex(x => new { x.TenantId, x.Status, x.OpenedAt });
            // FK indexes are explicit so the migration, snapshot and production query plan remain aligned.
            modelBuilder.Entity<OrganisationalBranch>().HasIndex(x => x.ParentBranchId);
            modelBuilder.Entity<CompanyMembership>().HasIndex(x => x.RoleId);
            modelBuilder.Entity<TenantSubscription>().HasIndex(x => x.PlanId);
            modelBuilder.Entity<TenantSubscription>().HasIndex(x => x.PendingPlanId);
            modelBuilder.Entity<TenantSubscription>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_TenantSubscriptions_PendingPlanSchedule",
                    "(\"PendingPlanId\" IS NULL) = (\"PendingPlanEffectiveAt\" IS NULL) AND (\"PendingPlanId\" IS NOT NULL OR (\"PendingSeatOverride\" IS NULL AND \"PendingCompanyOverride\" IS NULL))");
                t.HasCheckConstraint("CK_TenantSubscriptions_PendingSeatOverride",
                    "\"PendingSeatOverride\" IS NULL OR \"PendingSeatOverride\" > 0");
                t.HasCheckConstraint("CK_TenantSubscriptions_PendingCompanyOverride",
                    "\"PendingCompanyOverride\" IS NULL OR \"PendingCompanyOverride\" > 0");
            });
            modelBuilder.Entity<TenantLifecycleJob>().HasIndex(x => new { x.TenantId, x.JobType, x.IdempotencyKey })
                .IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            modelBuilder.Entity<TenantLifecycleJob>().ToTable(t =>
                t.HasCheckConstraint("CK_TenantLifecycleJobs_RenewalIdempotencyKey",
                    "\"IdempotencyKey\" IS NULL OR (\"JobType\" = 'Renewal' AND length(\"IdempotencyKey\") BETWEEN 8 AND 128 AND \"IdempotencyKey\" ~ '^[A-Za-z0-9_.:-]+$')"));
            modelBuilder.Entity<TenantJurisdiction>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<TenantJurisdiction>().HasIndex(x => x.CountryCode);
            modelBuilder.Entity<TenantOnboarding>().HasIndex(x => x.DeploymentProfileId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.AcceptedUserId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.TenantId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.AcceptedUserId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.InvitedBy);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.RoleId);
            modelBuilder.Entity<Department>().HasIndex(x => x.BranchId);
            modelBuilder.Entity<CostCentre>().HasIndex(x => x.BranchId);
            modelBuilder.Entity<TenantSlaPolicy>().Property(x => x.BusinessHoursJson).HasColumnType("jsonb");
            modelBuilder.Entity<PlatformAuditEvent>().HasIndex(x => new { x.TenantId, x.CreatedAt });
            modelBuilder.Entity<OrganisationalBranch>().Property(x => x.Code).HasMaxLength(40);
            modelBuilder.Entity<SubscriptionPlan>().Property(x => x.ModuleCodesJson).HasColumnType("jsonb");
            modelBuilder.Entity<DeploymentProfile>().Property(x => x.ConfigurationJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantJurisdiction>().Property(x => x.TaxConfigurationJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantOnboarding>().Property(x => x.CompletedStepsJson).HasColumnType("jsonb");
            modelBuilder.Entity<PlatformAuditEvent>().Property(x => x.DetailsJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantOperationalCheck>().Property(x => x.DetailsJson).HasColumnType("jsonb");

            // Explicitly model every FK created by the enterprise platform migration.
            modelBuilder.Entity<WorkflowRequest>().HasOne<FundCentre>().WithMany()
                .HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict);
                        modelBuilder.Entity<WorkflowApproval>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<OrganisationalBranch>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<OrganisationalBranch>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.ParentBranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<Role>().WithMany()
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<SubscriptionPlan>().WithMany()
                .HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<SubscriptionPlan>().WithMany()
                .HasForeignKey(x => x.PendingPlanId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<JurisdictionProfile>().WithMany()
                .HasForeignKey(x => x.CountryCode).HasPrincipalKey(x => x.CountryCode).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantOnboarding>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantOnboarding>().HasOne<DeploymentProfile>().WithMany()
                .HasForeignKey(x => x.DeploymentProfileId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.AcceptedUserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<Role>().WithMany()
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.InvitedBy).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.AcceptedUserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Department>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CostCentre>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSlaPolicy>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSlaIncident>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

            // ---- Decimal precision: NUMERIC(20,6) everywhere per PRD Section 5 ----
            // ---- Dates: every DateTime is stored/read as UTC. Npgsql refuses to write a DateTime whose
            //      Kind is Unspecified (e.g. "2026-10-31" bound from JSON, or new DateTime(y, m, 1)) to a
            //      `timestamp with time zone` column, which would otherwise fail the first posting of a month.
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                    {
                        property.SetColumnType("numeric(20,6)");
                    }
                    else if (property.ClrType == typeof(DateTime))
                    {
                        property.SetValueConverter(UtcConverter);
                    }
                    else if (property.ClrType == typeof(DateTime?))
                    {
                        property.SetValueConverter(NullableUtcConverter);
                    }
                }
            }

            // ---- Unique/business indexes ----
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.StatementReference }).IsUnique().HasDatabaseName("UX_ExternalCashbookBatch_StatementIdentity");
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => x.ExpectedCashSourceId);
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.ExpectedCashSourceId })
                .HasDatabaseName("IX_ExternalCashbookBatch_ExpectedCashSource");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasOne<PublicSectorExpectedCashSource>().WithMany().HasForeignKey(x => x.ExpectedCashSourceId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookBatch_ExpectedCashSource");
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.PeriodStart, x.PeriodEnd })
                .HasDatabaseName("IX_ExternalCashbookBatch_SourcePeriod");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>().HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.ExternalTransactionId }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransaction_ExternalIdentity");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>().HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.TransactionFingerprint }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransaction_Fingerprint");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceLedgerIdentifier).HasMaxLength(160).HasDefaultValue("");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceSystemCode).HasMaxLength(80);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceSystemName).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceAccountCode).HasMaxLength(100);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.StatementReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.OriginalFileName).HasMaxLength(255);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.MediaType).HasMaxLength(128);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.ParserVersion).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.Sha256).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.IndependentEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalSourceSystemCode).HasMaxLength(80);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalLedgerIdentifier).HasMaxLength(160);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalAccountCode).HasMaxLength(100);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalCurrency).HasMaxLength(3);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerName).HasMaxLength(160);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerRole).HasMaxLength(120);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerWorkContact).HasMaxLength(200);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerAuthorityEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerAuthorityReviewStatus).HasMaxLength(40).HasDefaultValue("NotRequired");
            modelBuilder.Entity<PublicSectorExpectedCashSource>().ToTable(t => t.HasCheckConstraint("CK_ExpectedCashSource_ExternalRegistration",
                "(\"SourceKind\" <> 'ExternalCashbook') OR (\"ExternalSourceSystemCode\" IS NOT NULL AND length(trim(\"ExternalSourceSystemCode\")) > 0 AND \"ExternalLedgerIdentifier\" IS NOT NULL AND length(trim(\"ExternalLedgerIdentifier\")) > 0 AND \"ExternalAccountCode\" IS NOT NULL AND length(trim(\"ExternalAccountCode\")) > 0 AND \"ExternalCurrency\" IS NOT NULL AND char_length(\"ExternalCurrency\") = 3 AND \"ExternalCreditsIncreaseBalance\" IS NOT NULL AND \"SourceOwnerName\" IS NOT NULL AND length(trim(\"SourceOwnerName\")) > 0 AND \"SourceOwnerRole\" IS NOT NULL AND length(trim(\"SourceOwnerRole\")) > 0 AND \"SourceOwnerWorkContact\" IS NOT NULL AND length(trim(\"SourceOwnerWorkContact\")) > 0 AND \"SourceOwnerAuthorityEvidenceReference\" IS NOT NULL AND length(trim(\"SourceOwnerAuthorityEvidenceReference\")) > 0 AND (\"Status\" <> 'Approved' OR (\"SourceOwnerAuthorityReviewStatus\" = 'DocumentaryEvidenceReviewed' AND \"SourceOwnerAuthorityReviewedBy\" IS NOT NULL AND \"SourceOwnerAuthorityReviewedAt\" IS NOT NULL)))"));
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.StatementReference }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.PeriodStart, x.PeriodEnd });
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Period", "\"PeriodEnd\" > \"PeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_ByteLength", "\"ByteLength\" > 0 AND octet_length(\"OriginalBytes\") = \"ByteLength\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Totals", "\"TotalDebits\" >= 0 AND \"TotalCredits\" >= 0 AND \"TransactionCount\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Balance", "CASE WHEN \"CreditsIncreaseBalance\" THEN \"OpeningBalance\" + \"TotalCredits\" - \"TotalDebits\" ELSE \"OpeningBalance\" + \"TotalDebits\" - \"TotalCredits\" END = \"ClosingBalance\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Review", "(\"Status\" = 0 AND \"IndependentEvidenceReference\" IS NULL AND \"IndependentlyReviewedBy\" IS NULL AND \"IndependentlyReviewedAt\" IS NULL) OR (\"Status\" = 1 AND \"ReviewWorkflowId\" IS NOT NULL AND length(trim(\"IndependentEvidenceReference\")) > 0 AND \"IndependentlyReviewedBy\" IS NOT NULL AND \"IndependentlyReviewedAt\" IS NOT NULL) OR \"Status\" = 2"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExternalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.SourceDocumentReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.Description).HasMaxLength(500);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExternalAccountCode).HasMaxLength(100);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.OriginalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.TransactionFingerprint).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExclusionReason).HasMaxLength(1000);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.ExternalTransactionId }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.TransactionFingerprint }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedBankTransactionId).IsUnique()
                .HasFilter("\"MatchedBankTransactionId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedBankTransaction");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedArReceiptId).IsUnique()
                .HasFilter("\"MatchedArReceiptId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedArReceipt");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedApPaymentId).IsUnique()
                .HasFilter("\"MatchedApPaymentId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedApPayment");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Review",
                    "(\"Status\" = 0 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR ((( \"Status\" = 1 AND \"MatchedBankTransactionId\" IS NOT NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 3 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NOT NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 4 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NOT NULL)) AND \"MatchedBy\" IS NOT NULL AND \"MatchedAt\" IS NOT NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 2 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND length(trim(\"ExclusionReason\")) > 0 AND \"ExcludedBy\" IS NOT NULL AND \"ExcludedAt\" IS NOT NULL)"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.Status })
                .HasDatabaseName("IX_ExternalCashbookTransaction_BatchStatus");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Amounts", "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_SourceLine", "\"SourceLineNumber\" > 1"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Identity", "length(trim(\"ExternalTransactionId\")) > 0 AND length(\"Currency\") = 3 AND length(\"TransactionFingerprint\") = 64"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ExternalCashbookImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_Batch");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.MatchedBankTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedBankTransaction");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ArReceipt>().WithMany().HasForeignKey(x => x.MatchedArReceiptId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedArReceipt");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ApPayment>().WithMany().HasForeignKey(x => x.MatchedApPaymentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedApPayment");

            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.TransferReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.EvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.FromTransactionId }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_From_Active");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.ToTransactionId }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_To_Active");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.TransferReference }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_TransferReference");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.WorkflowRequestId }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransferPair_Workflow");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => x.WorkflowRequestId)
                .HasDatabaseName("IX_ExternalCashbookTransferPair_WorkflowRequestId");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_DistinctRows", @"""FromTransactionId"" <> ""ToTransactionId"""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Amount", @"""Amount"" > 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Identity", @"length(trim(""TransferReference"")) > 0 AND length(""Currency"") = 3 AND length(trim(""EvidenceReference"")) > 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Decision", @"(""Status"" = 0 AND ""ApprovedBy"" IS NULL AND ""ApprovedAt"" IS NULL AND ""RejectedBy"" IS NULL AND ""RejectedAt"" IS NULL) OR (""Status"" = 1 AND ""ApprovedBy"" IS NOT NULL AND ""ApprovedAt"" IS NOT NULL AND ""RejectedBy"" IS NULL AND ""RejectedAt"" IS NULL) OR (""Status"" = 2 AND ""ApprovedBy"" IS NULL AND ""ApprovedAt"" IS NULL AND ""RejectedBy"" IS NOT NULL AND ""RejectedAt"" IS NOT NULL)"));
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany().HasForeignKey(x => x.FromTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_FromTransaction");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany().HasForeignKey(x => x.ToTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_ToTransaction");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<WorkflowRequest>().WithMany().HasForeignKey(x => x.WorkflowRequestId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_Workflow");

            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.PaymentReference }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.ApPaymentId })
                .IsUnique().HasFilter("\"ApPaymentId\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.BankStatementTransactionId })
                .IsUnique().HasFilter("\"BankStatementTransactionId\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweDswtWithholdingRecords_Amounts",
                    "\"GrossPaymentAmount\" > 0 AND \"WithholdingRate\" > 0 AND \"WithheldAmount\" > 0 AND \"SupplierRemittanceAmount\" >= 0 AND \"GrossPaymentAmount\" = \"WithheldAmount\" + \"SupplierRemittanceAmount\"");
                t.HasCheckConstraint("CK_ZimbabweDswtWithholdingRecords_TaxPeriod",
                    "\"TaxPeriodYear\" BETWEEN 2026 AND 9999 AND \"TaxPeriodMonth\" BETWEEN 1 AND 12");
            });
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.TaxPeriodYear, x.TaxPeriodMonth, x.Status });
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.TaxYear, x.TaxPeriod, x.ReturnVersion }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.SubmissionReference })
                .IsUnique().HasFilter("\"SubmissionReference\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtFiling>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxPeriod\" BETWEEN 1 AND 12 AND \"ReturnVersion\" >= 1");
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Amounts",
                    "\"TaxableIncome\" >= 0 AND \"TaxAmount\" >= 0 AND \"PaymentCount\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Hash",
                    "char_length(\"PayloadSha256\") = 64 AND char_length(\"IdempotencyKey\") = 64");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceOperator>().HasIndex(x =>
                new { x.CompanyId, x.OperatorLegalName, x.DomicileCountryCode }).IsUnique()
                .HasDatabaseName("UX_EcotOperator_CompanyNameCountry");
            modelBuilder.Entity<ZimbabweElectronicCommerceOperator>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotOperators_Identity",
                    "length(trim(\"OperatorLegalName\")) > 0 AND length(\"DomicileCountryCode\") = 2 AND \"DomicileCountryCode\" <> 'ZW' AND length(trim(\"OperatorIdentityEvidenceReference\")) > 0 AND \"OperatorKind\" IN (0, 1)");
                t.HasCheckConstraint("CK_ZimbabweEcotOperators_Representative",
                    "\"RepresentativeCountryCode\" IS NULL OR length(\"RepresentativeCountryCode\") = 2");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.SourceReference }).IsUnique()
                .HasDatabaseName("UX_EcotRevenue_OperatorSource");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.TaxYear, x.TaxQuarter, x.Status })
                .HasDatabaseName("IX_EcotRevenue_OperatorPeriodStatus");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Amounts",
                    "\"GrossRevenue\" > 0 AND \"TaxableGrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" <= \"GrossRevenue\" AND \"TaxRate\" IN (0, 0.05) AND \"TaxLiability\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"Currency\" = 'USD'");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Legacy",
                    "NOT \"RequiresLegacyThresholdReview\" OR (\"TaxableGrossRevenue\" = 0 AND \"TaxRate\" = 0 AND \"TaxLiability\" = 0)");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Reversal",
                    "\"ReversalOfId\" IS NULL OR (\"Status\" = 1 AND length(trim(\"ReversalReason\")) > 0 AND \"ReversalOfId\" <> \"Id\")");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>()
                .HasOne<ZimbabweElectronicCommerceOperator>().WithMany()
                .HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotRevenue_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x => x.OperatorId)
                .HasDatabaseName("IX_EcotRevenue_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x => x.ReversalOfId)
                .IsUnique().HasFilter("\"ReversalOfId\" IS NOT NULL")
                .HasDatabaseName("UX_EcotRevenue_Reversal");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>()
                .HasOne<ZimbabweElectronicCommerceRevenueRecord>().WithMany()
                .HasForeignKey(x => x.ReversalOfId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotRevenue_Reversal");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.TaxYear, x.TaxQuarter, x.ReturnVersion }).IsUnique()
                .HasDatabaseName("UX_EcotFiling_OperatorPeriodVersion");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.IdempotencyKey }).IsUnique()
                .HasDatabaseName("UX_EcotFiling_Idempotency");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.SubmissionReference }).IsUnique()
                .HasFilter("\"SubmissionReference\" IS NOT NULL")
                .HasDatabaseName("UX_EcotFiling_SubmissionReference");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x => x.OperatorId)
                .HasDatabaseName("IX_EcotFiling_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"ReturnVersion\" >= 1 AND \"Currency\" = 'USD'");
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Amounts",
                    "\"GrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" >= 0 AND \"ExcludedRevenue\" >= 0 AND \"LegacyRevenuePendingReview\" >= 0 AND \"TaxAmount\" >= 0 AND \"RevenueCount\" >= 0 AND \"TaxableRecordCount\" >= 0 AND \"ExcludedRecordCount\" >= 0 AND \"LegacyReviewCount\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Hash",
                    "char_length(\"PayloadSha256\") = 64 AND char_length(\"IdempotencyKey\") = 64");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>()
                .HasOne<ZimbabweElectronicCommerceOperator>().WithMany()
                .HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotFiling_Operator");
            modelBuilder.Entity<User>().HasIndex(u => new { u.CompanyId, u.Email }).IsUnique();
            modelBuilder.Entity<GlAccount>().HasIndex(a => new { a.CompanyId, a.Code }).IsUnique();
            modelBuilder.Entity<Customer>().HasIndex(c => new { c.CompanyId, c.Code }).IsUnique();
            modelBuilder.Entity<Supplier>().HasIndex(s => new { s.CompanyId, s.Code }).IsUnique();
            modelBuilder.Entity<InventoryItem>().HasIndex(i => new { i.CompanyId, i.Sku }).IsUnique();
            modelBuilder.Entity<Employee>().HasIndex(e => new { e.CompanyId, e.EmployeeNo }).IsUnique();
            modelBuilder.Entity<ArInvoice>().HasIndex(i => new { i.CompanyId, i.InvoiceNo }).IsUnique();
            modelBuilder.Entity<ApInvoice>().HasIndex(i => new { i.CompanyId, i.InvoiceNo }).IsUnique();
            modelBuilder.Entity<JournalEntry>().HasIndex(j => new { j.CompanyId, j.EntryNo }).IsUnique();

            // ---- Integrity safeguards (repository audit findings 4, 5, 8; design doc "essential database safeguards") ----
            // A journal can be reversed at most once: no two entries may reverse the same original
            // (PostgreSQL permits many NULLs in a unique index, so ordinary entries are unaffected).
            modelBuilder.Entity<JournalEntry>().HasIndex(j => j.ReversalOfId).IsUnique();
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => x.CashSourceSubmissionId)
                .HasDatabaseName("IX_CashSourceReconciliationLines_Submission");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.SourceRecordId })
                .IsUnique().HasFilter("\"IsExcluded\" = TRUE")
                .HasDatabaseName("UX_CashSourceReconciliationLine_Exclusion");
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasIndex(x => x.BudgetVersionId)
                .HasDatabaseName("IX_ExpectedCashSourceRegisterAttestation_BudgetVersionId");
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId })
                .HasDatabaseName("IX_ExpectedCashSourceRegisterAttestation_BudgetVersion");
            modelBuilder.Entity<TaxAccountMapping>().HasIndex(x => new { x.CompanyId, x.Purpose, x.TaxCodeId, x.VersionNumber }).IsUnique().AreNullsDistinct(false);
            modelBuilder.Entity<TaxAccountMapping>().HasIndex(x => new { x.CompanyId, x.Purpose, x.TaxCodeId, x.EffectiveFrom, x.EffectiveTo }).HasDatabaseName("IX_TaxAccountMappings_Effective");
            modelBuilder.Entity<InvoiceTaxComponent>().HasIndex(x => new { x.CompanyId, x.InvoiceKind, x.InvoiceId, x.JournalLineId, x.InvoiceLineId }).IsUnique();
            modelBuilder.Entity<InvoiceTaxComponent>().HasIndex(x => new { x.CompanyId, x.TaxAccountMappingId, x.InvoiceId });
            modelBuilder.Entity<InvoiceTaxComponent>().Property(x => x.InvoiceKind).HasMaxLength(2);
            modelBuilder.Entity<InvoiceTaxComponent>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_InvoiceTaxComponents_Amounts", "\"TaxableBase\" >= 0 AND \"Rate\" >= 0 AND \"Amount\" > 0");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_Kind", "\"InvoiceKind\" IN ('AR','AP')");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_TaxCode",
                    "((\"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_LineKind", "((\"TaxType\" = 0 AND \"InvoiceLineId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"InvoiceLineId\" IS NULL))");
            });
            modelBuilder.Entity<SettlementComponentAllocation>().Property(x => x.SettlementKind).HasMaxLength(2);
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().HasIndex(x => new { x.CompanyId, x.TaxType, x.TaxCodeId, x.VersionNumber }).IsUnique().AreNullsDistinct(false);
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().HasIndex(x => new { x.CompanyId, x.TaxType, x.TaxCodeId, x.EffectiveFrom, x.EffectiveTo }).HasDatabaseName("IX_PublicSectorTaxBudgetPolicies_Effective");
            modelBuilder.Entity<SettlementComponentAllocation>().HasIndex(x => new { x.CompanyId, x.SettlementKind, x.SettlementAllocationId, x.InvoiceLineId, x.TaxComponentId }).IsUnique().HasDatabaseName("IX_SettlementComponentAllocations_Allocation");
            modelBuilder.Entity<SettlementComponentAllocation>().HasIndex(x => x.TaxComponentId).HasDatabaseName("IX_SettlementComponentAllocations_TaxComponentId");
            modelBuilder.Entity<SettlementComponentAllocation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Component",
                    "((\"ComponentKind\" = 0 AND \"InvoiceLineId\" IS NOT NULL AND \"TaxComponentId\" IS NULL) OR (\"ComponentKind\" = 1 AND \"InvoiceLineId\" IS NULL AND \"TaxComponentId\" IS NOT NULL))");
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Amount", "\"AmountApplied\" > 0");
                t.HasCheckConstraint("CK_SettlementComponentAllocations_TaxRemittance",
                    "\"SettlementKind\" <> 'TX' OR \"ComponentKind\" = 1");
            });
            modelBuilder.Entity<TaxAccountMapping>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_TaxAccountMappings_Version", "\"VersionNumber\" > 0");
                t.HasCheckConstraint("CK_TaxAccountMappings_Period", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\"");
                t.HasCheckConstraint("CK_TaxAccountMappings_Purpose",
                    "((\"Purpose\" IN ('AR-VAT-OUTPUT','AP-VAT-INPUT') AND \"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"Purpose\" = 'AP-WHT-PAYABLE' AND \"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
            });
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Version", "\"VersionNumber\" > 0");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Period", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\"");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Separate", "\"Treatment\" <> 2 OR (\"BudgetGlAccountId\" IS NOT NULL AND \"FundCentreId\" IS NOT NULL)");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_TaxCode",
                    "((\"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
            });
            modelBuilder.Entity<SettlementComponentAllocation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Kind", "\"SettlementKind\" IN ('AR','AP','TX')");
            });
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                 .HasIndex(x => new { x.CompanyId, x.BudgetVersionLineId })
                .HasDatabaseName("IX_PublicSectorBudgetVarianceExplanation_Line");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.SourceRecordId, x.BudgetExecutionActualId })
                .IsUnique().HasDatabaseName("UX_CashSourceReconciliationLine_Allocation");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => x.BudgetExecutionActualId)
                .HasDatabaseName("IX_PublicSectorCashSourceReconciliationLines_BudgetExecutionActualId");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.BudgetExecutionActualId }).IsUnique()
                .HasFilter("\"BudgetExecutionActualId\" IS NOT NULL")
                .HasDatabaseName("UX_CashSourceReconciliationLine_Actual");
            // One accounting period per company per month (guards concurrent first-posting races).
            modelBuilder.Entity<AccountingPeriod>().HasIndex(p => new { p.CompanyId, p.Year, p.PeriodNo }).IsUnique();
            // An AR invoice is mirrored into the counterparty's books at most once.
            modelBuilder.Entity<IntercompanyTransaction>().HasIndex(t => t.SourceArInvoiceId).IsUnique();
            modelBuilder.Entity<ExceptionItem>().HasIndex(e => new { e.CompanyId, e.Status, e.Category });
            // Ledger lines: non-negative amounts, one side only, strictly positive FX rate.
            modelBuilder.Entity<Commitment>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_Commitments_RealisedAmount", "\"RealisedAmount\" >= 0 AND \"RealisedAmount\" <= \"Amount\"");
            });
            modelBuilder.Entity<CommitmentLedgerEntry>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_CommitmentLedgerEntry_Amounts", "\"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");
            });
            modelBuilder.Entity<CommitmentLedgerEntry>()
                .HasIndex(x => new { x.CompanyId, x.CommitmentId, x.Sequence }).IsUnique()
                .HasDatabaseName("UX_CommitmentLedgerEntry_Sequence");
            modelBuilder.Entity<CommitmentLedgerEntry>()
                .HasOne<Commitment>().WithMany().HasForeignKey(x => x.CommitmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CommitmentLedgerEntry_Commitment");
            modelBuilder.Entity<JournalLine>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_JournalLines_Amounts",
                    "\"Debit\" >= 0 AND \"Credit\" >= 0 AND NOT (\"Debit\" > 0 AND \"Credit\" > 0)");
                t.HasCheckConstraint("CK_JournalLines_ExchangeRate", "\"ExchangeRate\" > 0");
            });

            // ---- Relationships (delete behaviour Restrict to protect financial history) ----
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_CashSourceReconciliationLine_Amounts",
                    "(\"IsExcluded\" = TRUE AND \"BudgetExecutionActualId\" IS NULL AND \"AllocatedAmount\" = 0 AND length(trim(\"ExclusionReason\")) > 0) OR (\"IsExcluded\" = FALSE AND \"BudgetExecutionActualId\" IS NOT NULL AND \"AllocatedAmount\" > 0 AND \"ExclusionReason\" IS NULL)");
                t.HasCheckConstraint("CK_CashSourceReconciliationLine_SourceAmount", "\"SourceAmount\" > 0");
            });
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasOne<PublicSectorCashSourceSubmission>().WithMany()
                .HasForeignKey(x => x.CashSourceSubmissionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_CashSourceReconciliationLine_Submission");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasOne<PublicSectorBudgetExecutionActual>().WithMany()
                .HasForeignKey(x => x.BudgetExecutionActualId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_CashSourceReconciliationLine_Actual");

            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ExpectedCashSourceRegisterAttestation_Count", "\"ExpectedSourceCount\" > 0");
            });
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany()
                .HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ExpectedCashSourceRegisterAttestation_BudgetVersion");

            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_PublicSectorBudgetVarianceExplanation_Amount", "\"VarianceAmount\" <> 0");
            });
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany()
                .HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetVarianceExplanation_BudgetVersion");
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany()
                .HasForeignKey(x => x.BudgetVersionLineId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetVarianceExplanation_BudgetLine");

            modelBuilder.Entity<JournalEntry>()
                .HasMany(j => j.Lines)
                .WithOne(l => l.JournalEntry!)
                .HasForeignKey(l => l.JournalEntryId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ArInvoice>()
                .HasMany(i => i.Lines)
                .WithOne()
                .HasForeignKey(l => l.ArInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ApInvoice>()
                .HasMany(i => i.Lines)
                .WithOne()
                .HasForeignKey(l => l.ApInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<BomHeader>()
                .HasMany(b => b.Lines)
                .WithOne()
                .HasForeignKey(l => l.BomHeaderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PurchaseOrder>()
                .Property(p => p.Currency).HasMaxLength(3);
            modelBuilder.Entity<PurchaseOrder>()
                .HasMany(p => p.Lines)
                .WithOne()
                .HasForeignKey(l => l.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SalesOrder>()
                .HasMany(o => o.Lines)
                .WithOne()
                .HasForeignKey(l => l.SalesOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Vendor>().Property(v => v.IsBlacklisted).HasDefaultValue(false);
            modelBuilder.Entity<PayrollRun>().Property(p => p.Currency).HasDefaultValue("USD");
            modelBuilder.Entity<PayrollRun>()
                .HasMany(p => p.Lines)
                .WithOne()
                .HasForeignKey(l => l.PayrollRunId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Project>()
                .HasMany(p => p.Tasks)
                .WithOne()
                .HasForeignKey(t => t.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            // ---- Global tenant-isolation query filters (mirrors PostgreSQL RLS) ----
            ApplyTenantFilter<OrganisationalBranch>(modelBuilder);
            ApplyTenantFilter<CompanyMembership>(modelBuilder);
            ApplyTenantFilter<Role>(modelBuilder);
            modelBuilder.Entity<User>().HasQueryFilter(u => CurrentCompanyId != null &&
                (u.CompanyId == CurrentCompanyId || (CurrentUserId != null && CompanyMemberships.Any(m =>
                    m.UserId == u.Id && m.CompanyId == CurrentCompanyId && m.IsActive &&
                    (!m.ValidFrom.HasValue || m.ValidFrom <= DateTime.UtcNow) &&
                    (!m.ValidTo.HasValue || m.ValidTo > DateTime.UtcNow)))));
            ApplyTenantFilter<AuditLogEntry>(modelBuilder);
            ApplyTenantFilter<WorkflowRequest>(modelBuilder);
            ApplyTenantFilter<WorkflowApproval>(modelBuilder);
            ApplyTenantFilter<GlAccount>(modelBuilder);
            ApplyTenantFilter<AccountingPeriod>(modelBuilder);
            ApplyTenantFilter<CostCentre>(modelBuilder);
            ApplyTenantFilter<StatisticalAccount>(modelBuilder);
            ApplyTenantFilter<JournalEntry>(modelBuilder);
            // JournalLine has no direct company key; enforce its required parent scope.
            // This also protects direct DbSet queries, not only Include() navigation paths.
            modelBuilder.Entity<JournalLine>().HasQueryFilter(line =>
                CurrentCompanyId != null &&
                line.JournalEntry != null &&
                line.JournalEntry.CompanyId == CurrentCompanyId);
            ApplyTenantFilter<ExchangeRate>(modelBuilder);
            ApplyTenantFilter<TaxCode>(modelBuilder);
            ApplyTenantFilter<TaxAccountMapping>(modelBuilder);
            ApplyTenantFilter<InvoiceTaxComponent>(modelBuilder);
            ApplyTenantFilter<PayeTaxBand>(modelBuilder);
            ApplyTenantFilter<Customer>(modelBuilder);
            ApplyTenantFilter<ArInvoice>(modelBuilder);
            ApplyTenantFilter<ArReceipt>(modelBuilder);
            ApplyTenantFilter<Supplier>(modelBuilder);
            ApplyTenantFilter<ApInvoice>(modelBuilder);
            ApplyTenantFilter<ApPayment>(modelBuilder);
            ApplyTenantFilter<ZimbabweDswtWithholdingRecord>(modelBuilder);
            ApplyTenantFilter<BankAccount>(modelBuilder);
            ApplyTenantFilter<BankTransaction>(modelBuilder);
            ApplyTenantFilter<Warehouse>(modelBuilder);
            ApplyTenantFilter<InventoryItem>(modelBuilder);
            ApplyTenantFilter<InventoryCostLayer>(modelBuilder);
            ApplyTenantFilter<InventoryMovement>(modelBuilder);
            ApplyTenantFilter<AssetCategory>(modelBuilder);
            ApplyTenantFilter<FixedAsset>(modelBuilder);
            ApplyTenantFilter<DepreciationEntry>(modelBuilder);
            ApplyTenantFilter<Department>(modelBuilder);
            ApplyTenantFilter<Employee>(modelBuilder);
            ApplyTenantFilter<PayrollRun>(modelBuilder);
            ApplyTenantFilter<LeaveRequest>(modelBuilder);
            ApplyTenantFilter<Vendor>(modelBuilder);
            ApplyTenantFilter<PurchaseOrder>(modelBuilder);
            ApplyTenantFilter<GoodsReceipt>(modelBuilder);
            ApplyTenantFilter<CrmLead>(modelBuilder);
            ApplyTenantFilter<SalesOrder>(modelBuilder);
            ApplyTenantFilter<BomHeader>(modelBuilder);
            ApplyTenantFilter<WorkOrder>(modelBuilder);
            ApplyTenantFilter<Project>(modelBuilder);
            ApplyTenantFilter<ProjectTask>(modelBuilder);
            ApplyTenantFilter<Timesheet>(modelBuilder);
            ApplyTenantFilter<Segment>(modelBuilder);
            ApplyTenantFilter<DividendDeclaration>(modelBuilder);
            ApplyTenantFilter<FinancialStatementNote>(modelBuilder);
            ApplyTenantFilter<ApprovalChain>(modelBuilder);
            ApplyTenantFilter<FdmsSubmission>(modelBuilder);
            ApplyTenantFilter<InterCompanyRule>(modelBuilder);
            ApplyTenantFilter<IntercompanyTransaction>(modelBuilder);
            ApplyTenantFilter<NettingBatch>(modelBuilder);
            ApplyTenantFilter<FundCentre>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetAllocation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVersion>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVersionLine>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetReconciliation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetExecutionActual>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashPeriodAttestation>(modelBuilder);
            ApplyTenantFilter<PublicSectorExpectedCashSource>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashSourceSubmission>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashSourceReconciliationLine>(modelBuilder);
            ApplyTenantFilter<PublicSectorExpectedCashSourceRegisterAttestation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVarianceExplanation>(modelBuilder);
            ApplyTenantFilter<PublicSectorTaxBudgetPolicy>(modelBuilder);
            ApplyTenantFilter<SettlementComponentAllocation>(modelBuilder);
            ApplyTenantFilter<Commitment>(modelBuilder);
            ApplyTenantFilter<CommitmentLedgerEntry>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionPolicy>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionMapping>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionLedgerEvent>(modelBuilder);
            ApplyTenantFilter<BankStatementImportBatch>(modelBuilder);
            ApplyTenantFilter<BankStatementImportedTransaction>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookImportBatch>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookImportedTransaction>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookTransferPair>(modelBuilder);
            ApplyTenantFilter<TenderNotice>(modelBuilder);
            ApplyTenantFilter<ProcurementLifecycleEvent>(modelBuilder);
            ApplyTenantFilter<AssetVerificationBatch>(modelBuilder);
            ApplyTenantFilter<AssetRevaluation>(modelBuilder);
            ApplyTenantFilter<Grant>(modelBuilder);
            ApplyTenantFilter<SubAward>(modelBuilder);
            ApplyTenantFilter<Beneficiary>(modelBuilder);
            ApplyTenantFilter<Distribution>(modelBuilder);
            ApplyTenantFilter<GrantCloseoutChecklist>(modelBuilder);
            ApplyTenantFilter<TenderBid>(modelBuilder);
            ApplyTenantFilter<ExceptionItem>(modelBuilder);
            ApplyTenantFilter<IdempotencyRecord>(modelBuilder);
            ApplyTenantFilter<RefreshToken>(modelBuilder);
            ApplyTenantFilter<MfaRecoveryCode>(modelBuilder);
            ApplyTenantFilter<CompanySetting>(modelBuilder);
            ApplyTenantFilter<SoDConflictRule>(modelBuilder);
            ApplyTenantFilter<ApprovalDelegation>(modelBuilder);
            ApplyTenantFilter<ApprovalMatrixTier>(modelBuilder);
            ApplyTenantFilter<MaterialityConfiguration>(modelBuilder);
            ApplyTenantFilter<ControlException>(modelBuilder);
            ApplyTenantFilter<AccountingPolicyVersion>(modelBuilder);
            ApplyTenantFilter<AccrualSchedule>(modelBuilder);
            ApplyTenantFilter<PrepaymentSchedule>(modelBuilder);
            ApplyTenantFilter<RevenueContract>(modelBuilder);
            ApplyTenantFilter<ImpairmentAssessment>(modelBuilder);
            ApplyTenantFilter<InventoryNrvAssessment>(modelBuilder);
            ApplyTenantFilter<EclLossRate>(modelBuilder);
            ApplyTenantFilter<EclProvisionRun>(modelBuilder);
            ApplyTenantFilter<CreditLimitOverride>(modelBuilder);
            ApplyTenantFilter<ArCreditNote>(modelBuilder);
            ApplyTenantFilter<ApPaymentRun>(modelBuilder);
            ApplyTenantFilter<SupplierBankChange>(modelBuilder);
            ApplyTenantFilter<BankReconciliation>(modelBuilder);
            ApplyTenantFilter<PettyCashFund>(modelBuilder);
            ApplyTenantFilter<PettyCashVoucher>(modelBuilder);
            ApplyTenantFilter<ReconciliationRun>(modelBuilder);
            ApplyTenantFilter<PeriodCloseTask>(modelBuilder);
            ApplyTenantFilter<AuditEvidenceReference>(modelBuilder);
            ApplyTenantFilter<ControlTestResult>(modelBuilder);
            ApplyTenantFilter<JobExecution>(modelBuilder);
            ApplyTenantFilter<StatutoryRate>(modelBuilder);
            ApplyTenantFilter<IntegrationEndpoint>(modelBuilder);
            ApplyTenantFilter<IntegrationMessage>(modelBuilder);

            // ---- Controls & automation: relationships and integrity indexes ----
            // Existing rows must keep working after the migration: accounts stay postable, existing invoices need no match.
            // (EF Core 8 sends an explicit false even when the column default is true.)
            modelBuilder.Entity<GlAccount>().Property(a => a.IsMonetary).HasDefaultValue(false);
            modelBuilder.Entity<GlAccount>().Property(a => a.IsPostable).HasDefaultValue(true);
            modelBuilder.Entity<ApInvoice>().Property(i => i.MatchStatus).HasDefaultValue("NotRequired");
            modelBuilder.Entity<IdempotencyRecord>().HasIndex(r => new { r.CompanyId, r.Scope, r.Key }).IsUnique();
            modelBuilder.Entity<RefreshToken>().HasIndex(r => r.TokenHash).IsUnique();
            modelBuilder.Entity<RefreshToken>().HasIndex(r => new { r.UserId, r.FamilyId });
            modelBuilder.Entity<MfaRecoveryCode>().HasIndex(r => new { r.UserId, r.CodeHash });
            modelBuilder.Entity<CompanySetting>().HasIndex(r => new { r.CompanyId, r.Key }).IsUnique();
            modelBuilder.Entity<ControlException>().HasIndex(r => new { r.CompanyId, r.Fingerprint }).IsUnique();
            modelBuilder.Entity<ControlException>().HasIndex(r => new { r.CompanyId, r.Status, r.Severity });
            modelBuilder.Entity<MaterialityConfiguration>().HasIndex(r => new { r.CompanyId, r.Version }).IsUnique();
            modelBuilder.Entity<AccountingPolicyVersion>().HasIndex(r => new { r.CompanyId, r.Area, r.Version }).IsUnique();
            modelBuilder.Entity<ApprovalMatrixTier>().HasIndex(r => new { r.CompanyId, r.EntityType, r.UpToAmount });
            modelBuilder.Entity<ApprovalDelegation>().HasIndex(r => new { r.CompanyId, r.DelegateUserId, r.ValidTo });
            modelBuilder.Entity<JobExecution>().HasIndex(r => new { r.CompanyId, r.JobCode, r.RunKey }).IsUnique();
            modelBuilder.Entity<IntegrationMessage>().HasIndex(r => new { r.CompanyId, r.Provider, r.ExternalRef }).IsUnique();
            modelBuilder.Entity<IntegrationMessage>().HasIndex(r => new { r.Status, r.NextAttemptAt });
            modelBuilder.Entity<RevenueContract>().HasIndex(r => new { r.CompanyId, r.ContractNo }).IsUnique();
            modelBuilder.Entity<ArCreditNote>().HasIndex(r => new { r.CompanyId, r.CreditNoteNo }).IsUnique();
            modelBuilder.Entity<ApPaymentRun>().HasIndex(r => new { r.CompanyId, r.RunNo }).IsUnique();
            modelBuilder.Entity<ReconciliationRun>().HasIndex(r => new { r.CompanyId, r.Area, r.AsOfDate });
            modelBuilder.Entity<PeriodCloseTask>().HasIndex(r => new { r.CompanyId, r.PeriodId, r.Code }).IsUnique();
            modelBuilder.Entity<AuditEvidenceReference>().HasIndex(r => new { r.CompanyId, r.EntityType, r.EntityId });
            modelBuilder.Entity<StatutoryRate>().HasIndex(r => new { r.CompanyId, r.Code, r.EffectiveFrom });
            modelBuilder.Entity<EclLossRate>().HasIndex(r => new { r.CompanyId, r.FromDays });
            // Duplicate supplier invoices are refused by the database too (cancelled invoices free the number).
            modelBuilder.Entity<ApInvoice>().HasIndex(i => new { i.CompanyId, i.SupplierId, i.SupplierInvoiceNo })
                .IsUnique().HasFilter("\"SupplierInvoiceNo\" IS NOT NULL AND \"Status\" <> 4");

            modelBuilder.Entity<PrepaymentSchedule>().HasMany(p => p.Lines).WithOne().HasForeignKey(l => l.PrepaymentScheduleId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<RevenueContract>().HasMany(c => c.Obligations).WithOne().HasForeignKey(o => o.RevenueContractId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PerformanceObligation>().HasMany(o => o.Schedule).WithOne().HasForeignKey(l => l.PerformanceObligationId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ApPaymentRun>().HasMany(r => r.Items).WithOne().HasForeignKey(i => i.ApPaymentRunId).OnDelete(DeleteBehavior.Cascade);

            // ---- Additional relationships for the expanded modules ----
            modelBuilder.Entity<WorkflowRequest>()
                .HasMany(w => w.Approvals)
                .WithOne()
                .HasForeignKey(a => a.WorkflowRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ApprovalChain>()
                .HasMany(c => c.Tiers)
                .WithOne()
                .HasForeignKey(t => t.ApprovalChainId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TenderNotice>()
                .HasMany(t => t.Bids)
                .WithOne()
                .HasForeignKey(b => b.TenderNoticeId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AssetVerificationBatch>()
                .HasMany(b => b.Scans)
                .WithOne()
                .HasForeignKey(s => s.AssetVerificationBatchId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Grant>()
                .HasMany(g => g.BudgetLines)
                .WithOne()
                .HasForeignKey(l => l.GrantId)
                .OnDelete(DeleteBehavior.Cascade);

            // Unique business keys for the new modules
            modelBuilder.Entity<FundCentre>().HasIndex(f => new { f.CompanyId, f.Code, f.FinancialYear }).IsUnique();
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasIndex(a => new { a.CompanyId, a.FundCentreId, a.GlAccountId, a.CostCentreId, a.FinancialYear })
                .IsUnique().HasFilter("\"CostCentreId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetAllocation_Dimension");
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasIndex(a => new { a.CompanyId, a.FundCentreId, a.GlAccountId, a.FinancialYear })
                .IsUnique().HasFilter("\"CostCentreId\" IS NULL")
                .HasDatabaseName("UX_PublicSectorBudgetAllocation_Unassigned");
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetAllocations_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .HasIndex(x => new { x.CompanyId, x.FinancialYear, x.Kind, x.VersionNumber }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetVersion_Sequence");
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_Sequence", "\"VersionNumber\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_AmendmentNature",
                    "\"AmendmentNature\" IS NULL OR \"AmendmentNature\" IN (0, 1, 2)"));
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.LineNumber }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetVersionLine_Number");
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersionLine_Amount", "\"Amount\" >= 0"));
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<PublicSectorBudgetVersion>().WithMany(x => x.Lines).HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(x => x.GlAccountId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ArInvoiceLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ApInvoiceLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.StatementPeriodStart, x.StatementPeriodEnd, x.StatementEntityScope, x.Type, x.StatementSection, x.SourceFingerprint }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetRecon_SourceScope");
            modelBuilder.Entity<PublicSectorBudgetReconciliation>().Property(x => x.SourceFingerprint).HasMaxLength(128);
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetRecon_StatementPeriod",
                    "\"StatementPeriodStart\" IS NULL OR \"StatementPeriodEnd\" IS NULL OR \"StatementPeriodEnd\" > \"StatementPeriodStart\""));
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetRecon_NonZero",
                    "(\"IsNoDifferenceAttestation\" = TRUE AND \"RevenueAmount\" = 0 AND \"ExpenseAmount\" = 0 AND \"OperatingAmount\" = 0 AND \"InvestingAmount\" = 0 AND \"FinancingAmount\" = 0) OR (\"IsNoDifferenceAttestation\" = FALSE AND (\"RevenueAmount\" <> 0 OR \"ExpenseAmount\" <> 0 OR \"OperatingAmount\" <> 0 OR \"InvestingAmount\" <> 0 OR \"FinancingAmount\" <> 0))"));
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>().Property(x => x.PolicyReference).HasMaxLength(160);
            modelBuilder.Entity<ModifiedCashRecognitionMapping>().Property(x => x.SourceEventKind).HasMaxLength(80);
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>().Property(x => x.SourceEventKind).HasMaxLength(80);
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>().Property(x => x.EvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.VersionNumber }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashPolicy_Version");
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Period",
                    "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\""))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_ReportingPeriod",
                    "\"ReportingPeriodEnd\" > \"ReportingPeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Window", "\"PostPeriodRecognitionWindowDays\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Version", "\"VersionNumber\" > 0"));
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashPolicy_BudgetVersion");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasIndex(x => new { x.CompanyId, x.PolicyId, x.SourceEventKind }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashMapping_EventKind");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasOne<ModifiedCashRecognitionPolicy>().WithMany().HasForeignKey(x => x.PolicyId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashMapping_Policy");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany().HasForeignKey(x => x.BudgetVersionLineId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashMapping_BudgetLine");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => new { x.CompanyId, x.SourceEventId, x.EventKind }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashLedger_SourceEvent");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => x.OriginalEventId).IsUnique().HasFilter("\"OriginalEventId\" IS NOT NULL AND \"EventKind\" = 2")
                .HasDatabaseName("UX_ModifiedCashLedger_OneReversal");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => new { x.CompanyId, x.CommitmentId, x.Status, x.EventDate })
                .HasDatabaseName("IX_ModifiedCashLedger_CommitmentStatusDate");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashLedger_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<ModifiedCashRecognitionPolicy>().WithMany().HasForeignKey(x => x.PolicyId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_Policy");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<Commitment>().WithMany().HasForeignKey(x => x.CommitmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_Commitment");
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>()
                .HasIndex(x => new { x.CompanyId, x.GoodsReceiptLineId }).IsUnique()
                .HasDatabaseName("UX_PublicSectorGoodsReceiptAcceptance_Line");
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>().ToTable(t =>
                t.HasCheckConstraint("CK_PublicSectorGoodsReceiptAcceptance_Evidence",
                    "\"AcceptedQuantity\" >= 0 AND \"RejectedQuantity\" >= 0 AND \"AcceptedQuantity\" + \"RejectedQuantity\" > 0 AND length(trim(\"EvidenceReference\")) > 0 AND \"AcceptedBy\" <> '00000000-0000-0000-0000-000000000000'"));
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>()
                .HasOne<GoodsReceiptLine>().WithMany()
                .HasForeignKey(x => x.GoodsReceiptLineId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorGoodsReceiptAcceptance_GoodsReceiptLine");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<ModifiedCashRecognitionLedgerEvent>().WithMany().HasForeignKey(x => x.OriginalEventId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_OriginalEvent");

            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.SourceInstitution).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.SourceAccountReference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.StatementReference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.OriginalFileName).HasMaxLength(255);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.MediaType).HasMaxLength(128);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.ParserVersion).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.Sha256).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.AuthenticationEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.AuthenticationProviderCode).HasMaxLength(80);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.ProviderVerifiedSha256).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.StatementReference }).IsUnique()
                .HasDatabaseName("UX_BankStatementBatch_StatementIdentity");
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.PeriodStart, x.PeriodEnd })
                .HasDatabaseName("IX_BankStatementBatch_AccountPeriod");
            modelBuilder.Entity<BankStatementImportBatch>()
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Period", "\"PeriodEnd\" > \"PeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_ByteLength", "\"ByteLength\" > 0 AND octet_length(\"OriginalBytes\") = \"ByteLength\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Totals",
                    "\"TotalDebits\" >= 0 AND \"TotalCredits\" >= 0 AND \"TransactionCount\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Balance",
                    "\"OpeningBalance\" + \"TotalCredits\" - \"TotalDebits\" = \"ClosingBalance\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Authentication",
                    "(\"Status\" = 0 AND \"AuthenticationMethod\" = 0 AND \"AuthenticatedBy\" IS NULL AND \"AuthenticatedAt\" IS NULL AND \"AuthenticationEvidenceReference\" IS NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" = 1 AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" IN (2,3) AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND length(trim(\"AuthenticationProviderCode\")) > 0 AND \"ProviderVerifiedSha256\" = \"Sha256\") OR \"Status\" = 3"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Completeness",
                    "(\"Status\" = 2 AND \"CompletenessCertifiedBy\" IS NOT NULL AND \"CompletenessCertifiedAt\" IS NOT NULL) OR (\"Status\" <> 2 AND \"CompletenessCertifiedBy\" IS NULL AND \"CompletenessCertifiedAt\" IS NULL)"));
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementBatch_BankAccount");

            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.ExternalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Description).HasMaxLength(500);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Reference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.TransactionFingerprint).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.ExclusionReason).HasMaxLength(1000);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.ExternalTransactionId }).IsUnique()
                .HasDatabaseName("UX_BankStatementTransaction_ExternalIdentity");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.TransactionFingerprint }).IsUnique()
                .HasDatabaseName("UX_BankStatementTransaction_Fingerprint");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => x.MatchedBankTransactionId).IsUnique()
                .HasFilter("\"MatchedBankTransactionId\" IS NOT NULL")
                .HasDatabaseName("UX_BankStatementTransaction_MatchedBankTransaction");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.Status })
                .HasDatabaseName("IX_BankStatementTransaction_BatchStatus");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Amounts",
                    "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_SourceLine", "\"SourceLineNumber\" > 1"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Identity",
                    "length(trim(\"ExternalTransactionId\")) > 0 AND length(\"Currency\") = 3 AND length(\"TransactionFingerprint\") = 64"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Review",
                    "(\"Status\" = 0 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 1 AND \"MatchedBankTransactionId\" IS NOT NULL AND \"MatchedBy\" IS NOT NULL AND \"MatchedAt\" IS NOT NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 2 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND length(trim(\"ExclusionReason\")) > 0 AND \"ExcludedBy\" IS NOT NULL AND \"ExcludedAt\" IS NOT NULL)"));
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankStatementImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_Batch");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_BankAccount");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.MatchedBankTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_MatchedBankTransaction");

            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => new { x.CompanyId, x.SourceKind, x.SourceRecordId, x.BudgetVersionLineId })
                .IsUnique().HasFilter("\"ReversalOfId\" IS NULL AND \"Status\" <> 4")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_SourceAllocation");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => x.ReversalOfId).IsUnique()
                .HasFilter("\"ReversalOfId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_OneReversal");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => x.ReversalSourceRecordId).IsUnique()
                .HasFilter("\"ReversalSourceRecordId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_ReversalSource");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany()
                .HasForeignKey(x => x.ReversalSourceRecordId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetExecutionActual_ReversalCashbookSource");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => new { x.BudgetVersionId, x.EffectiveDate });
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_SourceAmount", "\"SourceAmount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_ExchangeRate", "\"ExchangeRateToBudgetCurrency\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.SourceAmount).HasColumnType("numeric(20,6)");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateToBudgetCurrency).HasColumnType("numeric(20,10)");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateSource).HasMaxLength(100);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateSourceReference).HasMaxLength(500);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ReversalReason).HasMaxLength(2000);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_BudgetVersion");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany().HasForeignKey(x => x.BudgetVersionLineId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_BudgetLine");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_FundCentre");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(x => x.GlAccountId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_GlAccount");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasIndex(x => x.ExpectedCashSourceId)
                .HasDatabaseName("IX_PublicSectorCashSourceSubmissions_ExpectedCashSourceId");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasIndex(x => new { x.CompanyId, x.ExpectedCashSourceId, x.SubmissionRevision }).IsUnique()
                .HasDatabaseName("UX_PublicSectorCashSourceSubmission_Revision");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Revision", "\"SubmissionRevision\" >= 1"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_RecordCount", "\"RecordCount\" >= 0"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Currency", "char_length(\"Currency\") = 3"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasOne<PublicSectorExpectedCashSource>().WithMany().HasForeignKey(x => x.ExpectedCashSourceId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashSourceSubmission_ExpectedSource");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashSourceSubmission_BudgetVersion");
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.SourceKind, x.SourceCode })
                .IsUnique().HasDatabaseName("UX_PublicSectorExpectedCashSource_Key");
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorExpectedCashSource_Period", "\"EffectiveTo\" > \"EffectiveFrom\""));
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExpectedCashSource_BudgetVersion");
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.PeriodStart, x.PeriodEnd })
                .IsUnique().HasDatabaseName("UX_PublicSectorCashPeriodAttestation_Period");
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashPeriodAttestation_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashPeriodAttestation_Counts",
                    "\"ObservedBankTransactionCount\" >= 0 AND \"ObservedArReceiptCount\" >= 0 AND \"ObservedApPaymentCount\" >= 0"));
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashPeriodAttestation_BudgetVersion");
            modelBuilder.Entity<ArInvoice>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(a => a.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(a => a.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(a => a.GlAccountId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(a => a.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Grant>().HasIndex(g => new { g.CompanyId, g.GrantNo }).IsUnique();
            modelBuilder.Entity<TenderNotice>().HasIndex(t => new { t.CompanyId, t.TenderNo }).IsUnique();
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasIndex(x => new { x.CompanyId, x.TenderNoticeId, x.Sequence }).IsUnique()
                .HasDatabaseName("UX_ProcurementLifecycleEvent_TenderSequence");
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasIndex(x => new { x.CompanyId, x.TenderNoticeId, x.IdempotencyKey }).IsUnique()
                .HasDatabaseName("UX_ProcurementLifecycleEvent_Idempotency");
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasOne<TenderNotice>().WithMany()
                .HasForeignKey(x => x.TenderNoticeId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ProcurementLifecycleEvents_TenderNotices");
            modelBuilder.Entity<ProcurementLifecycleEvent>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ProcurementLifecycleEvent_Sequence", "\"Sequence\" > 0");
                t.HasCheckConstraint("CK_ProcurementLifecycleEvent_Identity",
                    "length(trim(\"EventType\")) > 0 AND length(trim(\"IdempotencyKey\")) > 0 AND length(\"EventHash\") = 64 AND (length(\"PreviousEventHash\") = 0 OR length(\"PreviousEventHash\") = 64)");
            });
            modelBuilder.Entity<Segment>().HasIndex(s => new { s.CompanyId, s.Code }).IsUnique();
        }

        /// <summary>Fail-closed: no tenant context => no rows. See the class remarks.</summary>
        private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantEntity
        {
            modelBuilder.Entity<T>().HasQueryFilter(e => CurrentCompanyId != null && e.CompanyId == CurrentCompanyId);
        }

        // ---------------------------------------------------------------------------------------------
        // UTC normalisation
        // ---------------------------------------------------------------------------------------------
        private static readonly ValueConverter<DateTime, DateTime> UtcConverter =
            new(v => ToUtc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        private static readonly ValueConverter<DateTime?, DateTime?> NullableUtcConverter =
            new(v => v.HasValue ? ToUtc(v.Value) : v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

        /// <summary>Unspecified is taken as UTC (calendar date preserved); Local is converted.</summary>
        private static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        // ---------------------------------------------------------------------------------------------
        // SaveChanges: audit stamping + ledger immutability
        // ---------------------------------------------------------------------------------------------
        public override int SaveChanges()
        {
            StampAudit();
            EnforceLedgerImmutability();
            return base.SaveChanges();
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            StampAudit();
            EnforceLedgerImmutability();   // a violation surfaces through the returned Task, like any other save failure
            return await base.SaveChangesAsync(cancellationToken);
        }

        private void StampAudit()
        {
            var now = DateTime.UtcNow;
            foreach (var entry in ChangeTracker.Entries<BaseEntity>())
            {
                if (entry.State == EntityState.Added && entry.Entity.CreatedBy == null && CurrentUserId != null)
                {
                    entry.Entity.CreatedBy = CurrentUserId;
                }
                else if (entry.State == EntityState.Modified)
                {
                    entry.Entity.UpdatedAt = now;
                    if (CurrentUserId != null) entry.Entity.UpdatedBy = CurrentUserId;
                }
            }
        }

        private static readonly HashSet<string> PostedJournalMutableProperties =
            new() { nameof(JournalEntry.Status), nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };

        /// <summary>
        /// Posted history is append-only: journal lines never change once written, a posted journal may only
        /// move Posted -> Reversed (nothing else on it may be edited or deleted), and audit-log rows are never
        /// modified or removed. Errors in posted entries are corrected by reversal, not by editing
        /// (design document: "no silent edits to posted records").
        /// </summary>
        private void EnforceLedgerImmutability()
        {
            foreach (var entry in ChangeTracker.Entries<InvoiceTaxComponent>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Posted invoice tax-component provenance is immutable.");
            }
            foreach (var entry in ChangeTracker.Entries<SettlementComponentAllocation>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Cash settlement component allocations are immutable; correct them through reversal and replacement.");
            }
            foreach (var entry in ChangeTracker.Entries<TaxAccountMapping>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == TaxConfigurationStatus.Approved)
                    throw new InvalidOperationException("Approved tax-account mappings are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorTaxBudgetPolicy>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted &&
                    entry.Property(x => x.Status).OriginalValue == TaxConfigurationStatus.Approved)
                    throw new InvalidOperationException("Approved tax budget policies are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorBudgetReconciliation>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == PublicSectorBudgetReconciliationStatus.Approved)
                    throw new InvalidOperationException("Approved IPSAS 24 reconciliations are immutable. Reject and replace them using current source evidence.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionPolicy>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == ModifiedCashRecognitionPolicyStatus.Approved)
                    throw new InvalidOperationException("Approved modified-cash recognition policies are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionMapping>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Modified-cash recognition mappings are immutable; create a new policy version.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionLedgerEvent>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted &&
                    entry.Property(x => x.Status).OriginalValue == ModifiedCashLedgerEventStatus.Certified)
                    throw new InvalidOperationException("Certified modified-cash ledger events are immutable; correct them through a separately certified reversal.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorGoodsReceiptAcceptance>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Independent goods-receipt acceptance evidence is immutable and cannot be amended or deleted.");
            }

            foreach (var entry in ChangeTracker.Entries<BankStatementImportBatch>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Original bank statement files and import batches are retained and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(BankStatementImportBatch.AuthenticationMethod),
                        nameof(BankStatementImportBatch.AuthenticationEvidenceReference),
                        nameof(BankStatementImportBatch.AuthenticationProviderCode),
                        nameof(BankStatementImportBatch.ProviderVerifiedSha256),
                        nameof(BankStatementImportBatch.AuthenticationWorkflowId),
                        nameof(BankStatementImportBatch.AuthenticatedBy),
                        nameof(BankStatementImportBatch.AuthenticatedAt),
                        nameof(BankStatementImportBatch.Status),
                        nameof(BankStatementImportBatch.CompletenessCertifiedBy),
                        nameof(BankStatementImportBatch.CompletenessCertifiedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Original bank statement bytes, digest and source metadata are immutable.");
                }
            }
            foreach (var entry in ChangeTracker.Entries<BankStatementImportedTransaction>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Imported bank statement transactions cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(BankStatementImportedTransaction.Status),
                        nameof(BankStatementImportedTransaction.MatchedBankTransactionId),
                        nameof(BankStatementImportedTransaction.MatchedBy),
                        nameof(BankStatementImportedTransaction.MatchedAt),
                        nameof(BankStatementImportedTransaction.ExclusionReason),
                        nameof(BankStatementImportedTransaction.ExcludedBy),
                        nameof(BankStatementImportedTransaction.ExcludedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Imported bank statement transaction source data is immutable.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<PublicSectorExpectedCashSource>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Expected cash-source registrations are retained as audit evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified &&
                    entry.Property(x => x.Status).OriginalValue == "Approved" &&
                    entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                    throw new InvalidOperationException("Approved expected cash-source registrations are immutable. Create a new effective-dated registration revision.");
            }

            foreach (var entry in ChangeTracker.Entries<ExternalCashbookImportBatch>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Original external cashbook files and import batches are retained and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookImportBatch.ReviewWorkflowId),
                        nameof(ExternalCashbookImportBatch.IndependentEvidenceReference),
                        nameof(ExternalCashbookImportBatch.IndependentlyReviewedBy),
                        nameof(ExternalCashbookImportBatch.IndependentlyReviewedAt),
                        nameof(ExternalCashbookImportBatch.Status),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Property(x => x.Status).OriginalValue != ExternalCashbookImportStatus.PendingIndependentReview &&
                        entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                        throw new InvalidOperationException("An authenticated or rejected external cashbook batch is terminal and cannot be changed.");
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Original external cashbook bytes, digest, source identity, period and control totals are immutable.");
                }
            }
            foreach (var entry in ChangeTracker.Entries<ExternalCashbookImportedTransaction>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Imported external cashbook transaction rows cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookImportedTransaction.Status),
                        nameof(ExternalCashbookImportedTransaction.MatchedBankTransactionId),
                        nameof(ExternalCashbookImportedTransaction.MatchedArReceiptId),
                        nameof(ExternalCashbookImportedTransaction.MatchedApPaymentId),
                        nameof(ExternalCashbookImportedTransaction.MatchedBy),
                        nameof(ExternalCashbookImportedTransaction.MatchedAt),
                        nameof(ExternalCashbookImportedTransaction.ExclusionReason),
                        nameof(ExternalCashbookImportedTransaction.ExcludedBy),
                        nameof(ExternalCashbookImportedTransaction.ExcludedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Property(x => x.Status).OriginalValue != ExternalCashbookTransactionStatus.Imported &&
                        entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                        throw new InvalidOperationException("A matched or excluded external cashbook transaction is terminal and cannot be changed.");
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Imported external cashbook transaction source data is immutable.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<ExternalCashbookTransferPair>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Cashbook transfer-pair decisions are retained as audit evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookTransferPair.Status),
                        nameof(ExternalCashbookTransferPair.ApprovedBy),
                        nameof(ExternalCashbookTransferPair.ApprovedAt),
                        nameof(ExternalCashbookTransferPair.RejectedBy),
                        nameof(ExternalCashbookTransferPair.RejectedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Cashbook transfer-pair source links, transfer identity and proposal evidence are immutable.");
                    var original = entry.Property(x => x.Status).OriginalValue;
                    var current = entry.Property(x => x.Status).CurrentValue;
                    if (original != ExternalCashbookTransferPairStatus.PendingApproval ||
                        current is not (ExternalCashbookTransferPairStatus.Approved or ExternalCashbookTransferPairStatus.Rejected))
                        throw new InvalidOperationException("A cashbook transfer pair permits only one terminal decision from PendingApproval.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<JournalLine>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Journal lines are immutable. Correct a posted entry by reversing it.");
            }

            foreach (var entry in ChangeTracker.Entries<AuditLogEntry>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("The audit log is append-only and cannot be changed or deleted.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweDswtFiling>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("DSWT filing snapshots and their evidence cannot be deleted.");
                if (entry.State != EntityState.Modified) continue;

                var allowed = new HashSet<string>
                {
                    nameof(ZimbabweDswtFiling.Status),
                    nameof(ZimbabweDswtFiling.SubmittedAt), nameof(ZimbabweDswtFiling.SubmittedBy),
                    nameof(ZimbabweDswtFiling.SubmissionReference), nameof(ZimbabweDswtFiling.SubmissionEvidenceReference),
                    nameof(ZimbabweDswtFiling.AcknowledgedAt), nameof(ZimbabweDswtFiling.AcknowledgementReference),
                    nameof(ZimbabweDswtFiling.AcknowledgementEvidenceReference),
                    nameof(ZimbabweDswtFiling.PaymentConfirmedAt), nameof(ZimbabweDswtFiling.PaymentReference),
                    nameof(ZimbabweDswtFiling.PaymentAmount), nameof(ZimbabweDswtFiling.PaymentCurrency),
                    nameof(ZimbabweDswtFiling.PaymentEvidenceReference),
                    nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                };
                if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                    throw new InvalidOperationException("The DSWT return payload, hash and identity are immutable after preparation.");

                var original = entry.Property(x => x.Status).OriginalValue;
                var current = entry.Property(x => x.Status).CurrentValue;
                var expectedChanges = new HashSet<string> { nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };
                var validTransition =
                    (original == ZimbabweDswtFilingStatus.Prepared && current == ZimbabweDswtFilingStatus.Submitted) ||
                    (original == ZimbabweDswtFilingStatus.Submitted &&
                        current is ZimbabweDswtFilingStatus.Acknowledged or ZimbabweDswtFilingStatus.Rejected) ||
                    (original == ZimbabweDswtFilingStatus.Acknowledged && current == ZimbabweDswtFilingStatus.PaymentConfirmed);
                if (original == ZimbabweDswtFilingStatus.Prepared && current == ZimbabweDswtFilingStatus.Submitted)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.SubmittedAt), nameof(ZimbabweDswtFiling.SubmittedBy),
                        nameof(ZimbabweDswtFiling.SubmissionReference), nameof(ZimbabweDswtFiling.SubmissionEvidenceReference), nameof(ZimbabweDswtFiling.Status) });
                else if (original == ZimbabweDswtFilingStatus.Submitted &&
                    current is ZimbabweDswtFilingStatus.Acknowledged or ZimbabweDswtFilingStatus.Rejected)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.AcknowledgedAt), nameof(ZimbabweDswtFiling.AcknowledgementReference),
                        nameof(ZimbabweDswtFiling.AcknowledgementEvidenceReference), nameof(ZimbabweDswtFiling.Status) });
                else if (original == ZimbabweDswtFilingStatus.Acknowledged && current == ZimbabweDswtFilingStatus.PaymentConfirmed)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.PaymentConfirmedAt), nameof(ZimbabweDswtFiling.PaymentReference),
                        nameof(ZimbabweDswtFiling.PaymentAmount), nameof(ZimbabweDswtFiling.PaymentCurrency),
                        nameof(ZimbabweDswtFiling.PaymentEvidenceReference), nameof(ZimbabweDswtFiling.Status) });

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name);
                if (!validTransition || changed.Any(name => !expectedChanges.Contains(name)))
                    throw new InvalidOperationException(
                        $"A DSWT filing cannot move from {original} to {current} or alter evidence outside its permitted transition.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceOperator>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Foreign ECOT operator profiles are retained as statutory evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ZimbabweElectronicCommerceOperator.OperatorTin),
                        nameof(ZimbabweElectronicCommerceOperator.ResidentRepresentativeName),
                        nameof(ZimbabweElectronicCommerceOperator.ResidentRepresentativeTin),
                        nameof(ZimbabweElectronicCommerceOperator.RepresentativeCountryCode),
                        nameof(ZimbabweElectronicCommerceOperator.RepresentativeAppointedAt),
                        nameof(ZimbabweElectronicCommerceOperator.AppointmentReference),
                        nameof(ZimbabweElectronicCommerceOperator.AppointmentEvidenceReference),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotifiedAt),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotificationReference),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotificationEvidenceReference),
                        nameof(ZimbabweElectronicCommerceOperator.FirstQualifyingRevenueDate),
                        nameof(ZimbabweElectronicCommerceOperator.Status),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("The foreign operator's legal identity and domicile are immutable; representative and registration evidence must be updated through their governed workflow.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceRevenueRecord>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("ECOT revenue evidence is append-only. Correct an erroneous record through a separately evidenced reversal and replacement.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceFiling>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("ECOT filing snapshots and their evidence cannot be deleted.");
                if (entry.State != EntityState.Modified) continue;

                var allowed = new HashSet<string>
                {
                    nameof(ZimbabweElectronicCommerceFiling.Status),
                    nameof(ZimbabweElectronicCommerceFiling.SubmittedAt), nameof(ZimbabweElectronicCommerceFiling.SubmittedBy),
                    nameof(ZimbabweElectronicCommerceFiling.SubmissionReference), nameof(ZimbabweElectronicCommerceFiling.SubmissionEvidenceReference),
                    nameof(ZimbabweElectronicCommerceFiling.AcknowledgedAt), nameof(ZimbabweElectronicCommerceFiling.AcknowledgementReference),
                    nameof(ZimbabweElectronicCommerceFiling.AcknowledgementEvidenceReference),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentConfirmedAt), nameof(ZimbabweElectronicCommerceFiling.PaymentReference),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentAmount), nameof(ZimbabweElectronicCommerceFiling.PaymentCurrency),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentEvidenceReference),
                    nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                };
                if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                    throw new InvalidOperationException("The ECOT return payload, hash and identity are immutable after preparation.");

                var original = entry.Property(x => x.Status).OriginalValue;
                var current = entry.Property(x => x.Status).CurrentValue;
                var paymentOnly = original == current && original != ZimbabweEcotFilingStatus.Rejected &&
                    !entry.Property(x => x.PaymentConfirmedAt).OriginalValue.HasValue &&
                    entry.Property(x => x.PaymentConfirmedAt).CurrentValue.HasValue;
                var expectedChanges = new HashSet<string> { nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };
                var validTransition = paymentOnly ||
                    (original == ZimbabweEcotFilingStatus.Prepared && current == ZimbabweEcotFilingStatus.Submitted) ||
                    (original == ZimbabweEcotFilingStatus.Submitted &&
                        current is ZimbabweEcotFilingStatus.Acknowledged or ZimbabweEcotFilingStatus.Rejected);
                if (original == ZimbabweEcotFilingStatus.Prepared && current == ZimbabweEcotFilingStatus.Submitted)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.SubmittedAt),
                        nameof(ZimbabweElectronicCommerceFiling.SubmittedBy), nameof(ZimbabweElectronicCommerceFiling.SubmissionReference),
                        nameof(ZimbabweElectronicCommerceFiling.SubmissionEvidenceReference), nameof(ZimbabweElectronicCommerceFiling.Status) });
                else if (original == ZimbabweEcotFilingStatus.Submitted &&
                    current is ZimbabweEcotFilingStatus.Acknowledged or ZimbabweEcotFilingStatus.Rejected)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.AcknowledgedAt),
                        nameof(ZimbabweElectronicCommerceFiling.AcknowledgementReference),
                        nameof(ZimbabweElectronicCommerceFiling.AcknowledgementEvidenceReference),
                        nameof(ZimbabweElectronicCommerceFiling.Status) });
                if (paymentOnly)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.PaymentConfirmedAt),
                        nameof(ZimbabweElectronicCommerceFiling.PaymentReference), nameof(ZimbabweElectronicCommerceFiling.PaymentAmount),
                        nameof(ZimbabweElectronicCommerceFiling.PaymentCurrency), nameof(ZimbabweElectronicCommerceFiling.PaymentEvidenceReference) });

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name);
                if (!validTransition || changed.Any(name => !expectedChanges.Contains(name)))
                    throw new InvalidOperationException($"An ECOT filing cannot move from {original} to {current} or alter evidence outside its permitted transition.");
            }

            foreach (var entry in ChangeTracker.Entries<JournalEntry>())
            {
                if (entry.State is not (EntityState.Modified or EntityState.Deleted)) continue;

                var original = entry.Property(j => j.Status).OriginalValue;
                if (original is not (JournalStatus.Posted or JournalStatus.Reversed)) continue;

                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("A posted journal entry cannot be deleted. Reverse it instead.");

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToList();
                if (changed.Any(name => !PostedJournalMutableProperties.Contains(name)))
                    throw new InvalidOperationException("A posted journal entry cannot be edited. Reverse it and post a corrected entry.");

                var current = entry.Property(j => j.Status).CurrentValue;
                var statusChanged = current != original;
                var allowed = !statusChanged || (original == JournalStatus.Posted && current == JournalStatus.Reversed);
                if (!allowed)
                    throw new InvalidOperationException($"A journal entry cannot move from {original} to {current}.");
            }
        }
    }
}
)"));
            modelBuilder.Entity<TenantJurisdiction>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<TenantJurisdiction>().HasIndex(x => x.CountryCode);
            modelBuilder.Entity<TenantOnboarding>().HasIndex(x => x.DeploymentProfileId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.AcceptedUserId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasIndex(x => x.TenantId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.AcceptedUserId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.CompanyId);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.InvitedBy);
            modelBuilder.Entity<CompanyUserInvitation>().HasIndex(x => x.RoleId);
            modelBuilder.Entity<Department>().HasIndex(x => x.BranchId);
            modelBuilder.Entity<CostCentre>().HasIndex(x => x.BranchId);
            modelBuilder.Entity<TenantSlaPolicy>().Property(x => x.BusinessHoursJson).HasColumnType("jsonb");
            modelBuilder.Entity<PlatformAuditEvent>().HasIndex(x => new { x.TenantId, x.CreatedAt });
            modelBuilder.Entity<OrganisationalBranch>().Property(x => x.Code).HasMaxLength(40);
            modelBuilder.Entity<SubscriptionPlan>().Property(x => x.ModuleCodesJson).HasColumnType("jsonb");
            modelBuilder.Entity<DeploymentProfile>().Property(x => x.ConfigurationJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantJurisdiction>().Property(x => x.TaxConfigurationJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantOnboarding>().Property(x => x.CompletedStepsJson).HasColumnType("jsonb");
            modelBuilder.Entity<PlatformAuditEvent>().Property(x => x.DetailsJson).HasColumnType("jsonb");
            modelBuilder.Entity<TenantOperationalCheck>().Property(x => x.DetailsJson).HasColumnType("jsonb");

            // Explicitly model every FK created by the enterprise platform migration.
            modelBuilder.Entity<WorkflowRequest>().HasOne<FundCentre>().WithMany()
                .HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict);
                        modelBuilder.Entity<WorkflowApproval>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<OrganisationalBranch>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<OrganisationalBranch>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.ParentBranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyMembership>().HasOne<Role>().WithMany()
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<SubscriptionPlan>().WithMany()
                .HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSubscription>().HasOne<SubscriptionPlan>().WithMany()
                .HasForeignKey(x => x.PendingPlanId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantJurisdiction>().HasOne<JurisdictionProfile>().WithMany()
                .HasForeignKey(x => x.CountryCode).HasPrincipalKey(x => x.CountryCode).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantOnboarding>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantOnboarding>().HasOne<DeploymentProfile>().WithMany()
                .HasForeignKey(x => x.DeploymentProfileId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantAdministratorInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.AcceptedUserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<Company>().WithMany()
                .HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<Role>().WithMany()
                .HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.InvitedBy).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CompanyUserInvitation>().HasOne<User>().WithMany()
                .HasForeignKey(x => x.AcceptedUserId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Department>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CostCentre>().HasOne<OrganisationalBranch>().WithMany()
                .HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSlaPolicy>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<TenantSlaIncident>().HasOne<CustomerOrganisation>().WithMany()
                .HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

            // ---- Decimal precision: NUMERIC(20,6) everywhere per PRD Section 5 ----
            // ---- Dates: every DateTime is stored/read as UTC. Npgsql refuses to write a DateTime whose
            //      Kind is Unspecified (e.g. "2026-10-31" bound from JSON, or new DateTime(y, m, 1)) to a
            //      `timestamp with time zone` column, which would otherwise fail the first posting of a month.
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?))
                    {
                        property.SetColumnType("numeric(20,6)");
                    }
                    else if (property.ClrType == typeof(DateTime))
                    {
                        property.SetValueConverter(UtcConverter);
                    }
                    else if (property.ClrType == typeof(DateTime?))
                    {
                        property.SetValueConverter(NullableUtcConverter);
                    }
                }
            }

            // ---- Unique/business indexes ----
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.StatementReference }).IsUnique().HasDatabaseName("UX_ExternalCashbookBatch_StatementIdentity");
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => x.ExpectedCashSourceId);
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.ExpectedCashSourceId })
                .HasDatabaseName("IX_ExternalCashbookBatch_ExpectedCashSource");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasOne<PublicSectorExpectedCashSource>().WithMany().HasForeignKey(x => x.ExpectedCashSourceId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookBatch_ExpectedCashSource");
            modelBuilder.Entity<ExternalCashbookImportBatch>().HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.PeriodStart, x.PeriodEnd })
                .HasDatabaseName("IX_ExternalCashbookBatch_SourcePeriod");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>().HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.ExternalTransactionId }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransaction_ExternalIdentity");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>().HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.TransactionFingerprint }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransaction_Fingerprint");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceLedgerIdentifier).HasMaxLength(160).HasDefaultValue("");
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceSystemCode).HasMaxLength(80);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceSystemName).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.SourceAccountCode).HasMaxLength(100);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.StatementReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.OriginalFileName).HasMaxLength(255);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.MediaType).HasMaxLength(128);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.ParserVersion).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.Sha256).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .Property(x => x.IndependentEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalSourceSystemCode).HasMaxLength(80);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalLedgerIdentifier).HasMaxLength(160);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalAccountCode).HasMaxLength(100);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.ExternalCurrency).HasMaxLength(3);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerName).HasMaxLength(160);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerRole).HasMaxLength(120);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerWorkContact).HasMaxLength(200);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerAuthorityEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<PublicSectorExpectedCashSource>().Property(x => x.SourceOwnerAuthorityReviewStatus).HasMaxLength(40).HasDefaultValue("NotRequired");
            modelBuilder.Entity<PublicSectorExpectedCashSource>().ToTable(t => t.HasCheckConstraint("CK_ExpectedCashSource_ExternalRegistration",
                "(\"SourceKind\" <> 'ExternalCashbook') OR (\"ExternalSourceSystemCode\" IS NOT NULL AND length(trim(\"ExternalSourceSystemCode\")) > 0 AND \"ExternalLedgerIdentifier\" IS NOT NULL AND length(trim(\"ExternalLedgerIdentifier\")) > 0 AND \"ExternalAccountCode\" IS NOT NULL AND length(trim(\"ExternalAccountCode\")) > 0 AND \"ExternalCurrency\" IS NOT NULL AND char_length(\"ExternalCurrency\") = 3 AND \"ExternalCreditsIncreaseBalance\" IS NOT NULL AND \"SourceOwnerName\" IS NOT NULL AND length(trim(\"SourceOwnerName\")) > 0 AND \"SourceOwnerRole\" IS NOT NULL AND length(trim(\"SourceOwnerRole\")) > 0 AND \"SourceOwnerWorkContact\" IS NOT NULL AND length(trim(\"SourceOwnerWorkContact\")) > 0 AND \"SourceOwnerAuthorityEvidenceReference\" IS NOT NULL AND length(trim(\"SourceOwnerAuthorityEvidenceReference\")) > 0 AND (\"Status\" <> 'Approved' OR (\"SourceOwnerAuthorityReviewStatus\" = 'DocumentaryEvidenceReviewed' AND \"SourceOwnerAuthorityReviewedBy\" IS NOT NULL AND \"SourceOwnerAuthorityReviewedAt\" IS NOT NULL)))"));
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.StatementReference }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.SourceSystemCode, x.SourceAccountCode, x.PeriodStart, x.PeriodEnd });
            modelBuilder.Entity<ExternalCashbookImportBatch>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Period", "\"PeriodEnd\" > \"PeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_ByteLength", "\"ByteLength\" > 0 AND octet_length(\"OriginalBytes\") = \"ByteLength\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Totals", "\"TotalDebits\" >= 0 AND \"TotalCredits\" >= 0 AND \"TransactionCount\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Balance", "CASE WHEN \"CreditsIncreaseBalance\" THEN \"OpeningBalance\" + \"TotalCredits\" - \"TotalDebits\" ELSE \"OpeningBalance\" + \"TotalDebits\" - \"TotalCredits\" END = \"ClosingBalance\""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookBatch_Review", "(\"Status\" = 0 AND \"IndependentEvidenceReference\" IS NULL AND \"IndependentlyReviewedBy\" IS NULL AND \"IndependentlyReviewedAt\" IS NULL) OR (\"Status\" = 1 AND \"ReviewWorkflowId\" IS NOT NULL AND length(trim(\"IndependentEvidenceReference\")) > 0 AND \"IndependentlyReviewedBy\" IS NOT NULL AND \"IndependentlyReviewedAt\" IS NOT NULL) OR \"Status\" = 2"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExternalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.SourceDocumentReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.Description).HasMaxLength(500);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExternalAccountCode).HasMaxLength(100);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.OriginalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.TransactionFingerprint).HasMaxLength(64);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .Property(x => x.ExclusionReason).HasMaxLength(1000);
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.ExternalTransactionId }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.TransactionFingerprint }).IsUnique();
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedBankTransactionId).IsUnique()
                .HasFilter("\"MatchedBankTransactionId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedBankTransaction");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedArReceiptId).IsUnique()
                .HasFilter("\"MatchedArReceiptId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedArReceipt");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => x.MatchedApPaymentId).IsUnique()
                .HasFilter("\"MatchedApPaymentId\" IS NOT NULL")
                .HasDatabaseName("UX_ExternalCashbookTransaction_MatchedApPayment");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Review",
                    "(\"Status\" = 0 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR ((( \"Status\" = 1 AND \"MatchedBankTransactionId\" IS NOT NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 3 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NOT NULL AND \"MatchedApPaymentId\" IS NULL) OR (\"Status\" = 4 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NOT NULL)) AND \"MatchedBy\" IS NOT NULL AND \"MatchedAt\" IS NOT NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 2 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedArReceiptId\" IS NULL AND \"MatchedApPaymentId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND length(trim(\"ExclusionReason\")) > 0 AND \"ExcludedBy\" IS NOT NULL AND \"ExcludedAt\" IS NOT NULL)"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.Status })
                .HasDatabaseName("IX_ExternalCashbookTransaction_BatchStatus");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Amounts", "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_SourceLine", "\"SourceLineNumber\" > 1"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransaction_Identity", "length(trim(\"ExternalTransactionId\")) > 0 AND length(\"Currency\") = 3 AND length(\"TransactionFingerprint\") = 64"));
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ExternalCashbookImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_Batch");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.MatchedBankTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedBankTransaction");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ArReceipt>().WithMany().HasForeignKey(x => x.MatchedArReceiptId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedArReceipt");
            modelBuilder.Entity<ExternalCashbookImportedTransaction>()
                .HasOne<ApPayment>().WithMany().HasForeignKey(x => x.MatchedApPaymentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransaction_MatchedApPayment");

            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.TransferReference).HasMaxLength(160);
            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<ExternalCashbookTransferPair>().Property(x => x.EvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.FromTransactionId }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_From_Active");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.ToTransactionId }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_To_Active");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.TransferReference }).IsUnique()
                .HasFilter(@"""Status"" <> 2").HasDatabaseName("UX_ExternalCashbookTransferPair_TransferReference");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => new { x.CompanyId, x.WorkflowRequestId }).IsUnique()
                .HasDatabaseName("UX_ExternalCashbookTransferPair_Workflow");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasIndex(x => x.WorkflowRequestId)
                .HasDatabaseName("IX_ExternalCashbookTransferPair_WorkflowRequestId");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_DistinctRows", @"""FromTransactionId"" <> ""ToTransactionId"""))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Amount", @"""Amount"" > 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Identity", @"length(trim(""TransferReference"")) > 0 AND length(""Currency"") = 3 AND length(trim(""EvidenceReference"")) > 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ExternalCashbookTransferPair_Decision", @"(""Status"" = 0 AND ""ApprovedBy"" IS NULL AND ""ApprovedAt"" IS NULL AND ""RejectedBy"" IS NULL AND ""RejectedAt"" IS NULL) OR (""Status"" = 1 AND ""ApprovedBy"" IS NOT NULL AND ""ApprovedAt"" IS NOT NULL AND ""RejectedBy"" IS NULL AND ""RejectedAt"" IS NULL) OR (""Status"" = 2 AND ""ApprovedBy"" IS NULL AND ""ApprovedAt"" IS NULL AND ""RejectedBy"" IS NOT NULL AND ""RejectedAt"" IS NOT NULL)"));
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany().HasForeignKey(x => x.FromTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_FromTransaction");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany().HasForeignKey(x => x.ToTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_ToTransaction");
            modelBuilder.Entity<ExternalCashbookTransferPair>()
                .HasOne<WorkflowRequest>().WithMany().HasForeignKey(x => x.WorkflowRequestId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExternalCashbookTransferPair_Workflow");

            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.PaymentReference }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.ApPaymentId })
                .IsUnique().HasFilter("\"ApPaymentId\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.BankStatementTransactionId })
                .IsUnique().HasFilter("\"BankStatementTransactionId\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweDswtWithholdingRecords_Amounts",
                    "\"GrossPaymentAmount\" > 0 AND \"WithholdingRate\" > 0 AND \"WithheldAmount\" > 0 AND \"SupplierRemittanceAmount\" >= 0 AND \"GrossPaymentAmount\" = \"WithheldAmount\" + \"SupplierRemittanceAmount\"");
                t.HasCheckConstraint("CK_ZimbabweDswtWithholdingRecords_TaxPeriod",
                    "\"TaxPeriodYear\" BETWEEN 2026 AND 9999 AND \"TaxPeriodMonth\" BETWEEN 1 AND 12");
            });
            modelBuilder.Entity<ZimbabweDswtWithholdingRecord>().HasIndex(x => new { x.CompanyId, x.TaxPeriodYear, x.TaxPeriodMonth, x.Status });
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.TaxYear, x.TaxPeriod, x.ReturnVersion }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.IdempotencyKey }).IsUnique();
            modelBuilder.Entity<ZimbabweDswtFiling>().HasIndex(x => new { x.CompanyId, x.SubmissionReference })
                .IsUnique().HasFilter("\"SubmissionReference\" IS NOT NULL");
            modelBuilder.Entity<ZimbabweDswtFiling>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxPeriod\" BETWEEN 1 AND 12 AND \"ReturnVersion\" >= 1");
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Amounts",
                    "\"TaxableIncome\" >= 0 AND \"TaxAmount\" >= 0 AND \"PaymentCount\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweDswtFilings_Hash",
                    "char_length(\"PayloadSha256\") = 64 AND char_length(\"IdempotencyKey\") = 64");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceOperator>().HasIndex(x =>
                new { x.CompanyId, x.OperatorLegalName, x.DomicileCountryCode }).IsUnique()
                .HasDatabaseName("UX_EcotOperator_CompanyNameCountry");
            modelBuilder.Entity<ZimbabweElectronicCommerceOperator>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotOperators_Identity",
                    "length(trim(\"OperatorLegalName\")) > 0 AND length(\"DomicileCountryCode\") = 2 AND \"DomicileCountryCode\" <> 'ZW' AND length(trim(\"OperatorIdentityEvidenceReference\")) > 0 AND \"OperatorKind\" IN (0, 1)");
                t.HasCheckConstraint("CK_ZimbabweEcotOperators_Representative",
                    "\"RepresentativeCountryCode\" IS NULL OR length(\"RepresentativeCountryCode\") = 2");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.SourceReference }).IsUnique()
                .HasDatabaseName("UX_EcotRevenue_OperatorSource");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.TaxYear, x.TaxQuarter, x.Status })
                .HasDatabaseName("IX_EcotRevenue_OperatorPeriodStatus");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Amounts",
                    "\"GrossRevenue\" > 0 AND \"TaxableGrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" <= \"GrossRevenue\" AND \"TaxRate\" IN (0, 0.05) AND \"TaxLiability\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"Currency\" = 'USD'");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Legacy",
                    "NOT \"RequiresLegacyThresholdReview\" OR (\"TaxableGrossRevenue\" = 0 AND \"TaxRate\" = 0 AND \"TaxLiability\" = 0)");
                t.HasCheckConstraint("CK_ZimbabweEcotRevenue_Reversal",
                    "\"ReversalOfId\" IS NULL OR (\"Status\" = 1 AND length(trim(\"ReversalReason\")) > 0 AND \"ReversalOfId\" <> \"Id\")");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>()
                .HasOne<ZimbabweElectronicCommerceOperator>().WithMany()
                .HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotRevenue_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x => x.OperatorId)
                .HasDatabaseName("IX_EcotRevenue_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>().HasIndex(x => x.ReversalOfId)
                .IsUnique().HasFilter("\"ReversalOfId\" IS NOT NULL")
                .HasDatabaseName("UX_EcotRevenue_Reversal");
            modelBuilder.Entity<ZimbabweElectronicCommerceRevenueRecord>()
                .HasOne<ZimbabweElectronicCommerceRevenueRecord>().WithMany()
                .HasForeignKey(x => x.ReversalOfId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotRevenue_Reversal");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.OperatorId, x.TaxYear, x.TaxQuarter, x.ReturnVersion }).IsUnique()
                .HasDatabaseName("UX_EcotFiling_OperatorPeriodVersion");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.IdempotencyKey }).IsUnique()
                .HasDatabaseName("UX_EcotFiling_Idempotency");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x =>
                new { x.CompanyId, x.SubmissionReference }).IsUnique()
                .HasFilter("\"SubmissionReference\" IS NOT NULL")
                .HasDatabaseName("UX_EcotFiling_SubmissionReference");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().HasIndex(x => x.OperatorId)
                .HasDatabaseName("IX_EcotFiling_Operator");
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Period",
                    "\"TaxYear\" >= 2026 AND \"TaxQuarter\" BETWEEN 1 AND 4 AND \"ReturnVersion\" >= 1 AND \"Currency\" = 'USD'");
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Amounts",
                    "\"GrossRevenue\" >= 0 AND \"TaxableGrossRevenue\" >= 0 AND \"ExcludedRevenue\" >= 0 AND \"LegacyRevenuePendingReview\" >= 0 AND \"TaxAmount\" >= 0 AND \"RevenueCount\" >= 0 AND \"TaxableRecordCount\" >= 0 AND \"ExcludedRecordCount\" >= 0 AND \"LegacyReviewCount\" >= 0");
                t.HasCheckConstraint("CK_ZimbabweEcotFilings_Hash",
                    "char_length(\"PayloadSha256\") = 64 AND char_length(\"IdempotencyKey\") = 64");
            });
            modelBuilder.Entity<ZimbabweElectronicCommerceFiling>()
                .HasOne<ZimbabweElectronicCommerceOperator>().WithMany()
                .HasForeignKey(x => x.OperatorId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ZimbabweEcotFiling_Operator");
            modelBuilder.Entity<User>().HasIndex(u => new { u.CompanyId, u.Email }).IsUnique();
            modelBuilder.Entity<GlAccount>().HasIndex(a => new { a.CompanyId, a.Code }).IsUnique();
            modelBuilder.Entity<Customer>().HasIndex(c => new { c.CompanyId, c.Code }).IsUnique();
            modelBuilder.Entity<Supplier>().HasIndex(s => new { s.CompanyId, s.Code }).IsUnique();
            modelBuilder.Entity<InventoryItem>().HasIndex(i => new { i.CompanyId, i.Sku }).IsUnique();
            modelBuilder.Entity<Employee>().HasIndex(e => new { e.CompanyId, e.EmployeeNo }).IsUnique();
            modelBuilder.Entity<ArInvoice>().HasIndex(i => new { i.CompanyId, i.InvoiceNo }).IsUnique();
            modelBuilder.Entity<ApInvoice>().HasIndex(i => new { i.CompanyId, i.InvoiceNo }).IsUnique();
            modelBuilder.Entity<JournalEntry>().HasIndex(j => new { j.CompanyId, j.EntryNo }).IsUnique();

            // ---- Integrity safeguards (repository audit findings 4, 5, 8; design doc "essential database safeguards") ----
            // A journal can be reversed at most once: no two entries may reverse the same original
            // (PostgreSQL permits many NULLs in a unique index, so ordinary entries are unaffected).
            modelBuilder.Entity<JournalEntry>().HasIndex(j => j.ReversalOfId).IsUnique();
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => x.CashSourceSubmissionId)
                .HasDatabaseName("IX_CashSourceReconciliationLines_Submission");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.SourceRecordId })
                .IsUnique().HasFilter("\"IsExcluded\" = TRUE")
                .HasDatabaseName("UX_CashSourceReconciliationLine_Exclusion");
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasIndex(x => x.BudgetVersionId)
                .HasDatabaseName("IX_ExpectedCashSourceRegisterAttestation_BudgetVersionId");
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId })
                .HasDatabaseName("IX_ExpectedCashSourceRegisterAttestation_BudgetVersion");
            modelBuilder.Entity<TaxAccountMapping>().HasIndex(x => new { x.CompanyId, x.Purpose, x.TaxCodeId, x.VersionNumber }).IsUnique().AreNullsDistinct(false);
            modelBuilder.Entity<TaxAccountMapping>().HasIndex(x => new { x.CompanyId, x.Purpose, x.TaxCodeId, x.EffectiveFrom, x.EffectiveTo }).HasDatabaseName("IX_TaxAccountMappings_Effective");
            modelBuilder.Entity<InvoiceTaxComponent>().HasIndex(x => new { x.CompanyId, x.InvoiceKind, x.InvoiceId, x.JournalLineId, x.InvoiceLineId }).IsUnique();
            modelBuilder.Entity<InvoiceTaxComponent>().HasIndex(x => new { x.CompanyId, x.TaxAccountMappingId, x.InvoiceId });
            modelBuilder.Entity<InvoiceTaxComponent>().Property(x => x.InvoiceKind).HasMaxLength(2);
            modelBuilder.Entity<InvoiceTaxComponent>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_InvoiceTaxComponents_Amounts", "\"TaxableBase\" >= 0 AND \"Rate\" >= 0 AND \"Amount\" > 0");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_Kind", "\"InvoiceKind\" IN ('AR','AP')");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_TaxCode",
                    "((\"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
                t.HasCheckConstraint("CK_InvoiceTaxComponents_LineKind", "((\"TaxType\" = 0 AND \"InvoiceLineId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"InvoiceLineId\" IS NULL))");
            });
            modelBuilder.Entity<SettlementComponentAllocation>().Property(x => x.SettlementKind).HasMaxLength(2);
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().HasIndex(x => new { x.CompanyId, x.TaxType, x.TaxCodeId, x.VersionNumber }).IsUnique().AreNullsDistinct(false);
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().HasIndex(x => new { x.CompanyId, x.TaxType, x.TaxCodeId, x.EffectiveFrom, x.EffectiveTo }).HasDatabaseName("IX_PublicSectorTaxBudgetPolicies_Effective");
            modelBuilder.Entity<SettlementComponentAllocation>().HasIndex(x => new { x.CompanyId, x.SettlementKind, x.SettlementAllocationId, x.InvoiceLineId, x.TaxComponentId }).IsUnique().HasDatabaseName("IX_SettlementComponentAllocations_Allocation");
            modelBuilder.Entity<SettlementComponentAllocation>().HasIndex(x => x.TaxComponentId).HasDatabaseName("IX_SettlementComponentAllocations_TaxComponentId");
            modelBuilder.Entity<SettlementComponentAllocation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Component",
                    "((\"ComponentKind\" = 0 AND \"InvoiceLineId\" IS NOT NULL AND \"TaxComponentId\" IS NULL) OR (\"ComponentKind\" = 1 AND \"InvoiceLineId\" IS NULL AND \"TaxComponentId\" IS NOT NULL))");
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Amount", "\"AmountApplied\" > 0");
                t.HasCheckConstraint("CK_SettlementComponentAllocations_TaxRemittance",
                    "\"SettlementKind\" <> 'TX' OR \"ComponentKind\" = 1");
            });
            modelBuilder.Entity<TaxAccountMapping>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_TaxAccountMappings_Version", "\"VersionNumber\" > 0");
                t.HasCheckConstraint("CK_TaxAccountMappings_Period", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\"");
                t.HasCheckConstraint("CK_TaxAccountMappings_Purpose",
                    "((\"Purpose\" IN ('AR-VAT-OUTPUT','AP-VAT-INPUT') AND \"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"Purpose\" = 'AP-WHT-PAYABLE' AND \"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
            });
            modelBuilder.Entity<PublicSectorTaxBudgetPolicy>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Version", "\"VersionNumber\" > 0");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Period", "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\"");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_Separate", "\"Treatment\" <> 2 OR (\"BudgetGlAccountId\" IS NOT NULL AND \"FundCentreId\" IS NOT NULL)");
                t.HasCheckConstraint("CK_PublicSectorTaxBudgetPolicies_TaxCode",
                    "((\"TaxType\" = 0 AND \"TaxCodeId\" IS NOT NULL) OR (\"TaxType\" = 1 AND \"TaxCodeId\" IS NULL))");
            });
            modelBuilder.Entity<SettlementComponentAllocation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_SettlementComponentAllocations_Kind", "\"SettlementKind\" IN ('AR','AP','TX')");
            });
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                 .HasIndex(x => new { x.CompanyId, x.BudgetVersionLineId })
                .HasDatabaseName("IX_PublicSectorBudgetVarianceExplanation_Line");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.SourceRecordId, x.BudgetExecutionActualId })
                .IsUnique().HasDatabaseName("UX_CashSourceReconciliationLine_Allocation");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => x.BudgetExecutionActualId)
                .HasDatabaseName("IX_PublicSectorCashSourceReconciliationLines_BudgetExecutionActualId");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasIndex(x => new { x.CompanyId, x.CashSourceSubmissionId, x.BudgetExecutionActualId }).IsUnique()
                .HasFilter("\"BudgetExecutionActualId\" IS NOT NULL")
                .HasDatabaseName("UX_CashSourceReconciliationLine_Actual");
            // One accounting period per company per month (guards concurrent first-posting races).
            modelBuilder.Entity<AccountingPeriod>().HasIndex(p => new { p.CompanyId, p.Year, p.PeriodNo }).IsUnique();
            // An AR invoice is mirrored into the counterparty's books at most once.
            modelBuilder.Entity<IntercompanyTransaction>().HasIndex(t => t.SourceArInvoiceId).IsUnique();
            modelBuilder.Entity<ExceptionItem>().HasIndex(e => new { e.CompanyId, e.Status, e.Category });
            // Ledger lines: non-negative amounts, one side only, strictly positive FX rate.
            modelBuilder.Entity<Commitment>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_Commitments_RealisedAmount", "\"RealisedAmount\" >= 0 AND \"RealisedAmount\" <= \"Amount\"");
            });
            modelBuilder.Entity<CommitmentLedgerEntry>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_CommitmentLedgerEntry_Amounts", "\"RealisedAmountDelta\" >= 0 AND \"OutstandingAmount\" >= 0");
            });
            modelBuilder.Entity<CommitmentLedgerEntry>()
                .HasIndex(x => new { x.CompanyId, x.CommitmentId, x.Sequence }).IsUnique()
                .HasDatabaseName("UX_CommitmentLedgerEntry_Sequence");
            modelBuilder.Entity<CommitmentLedgerEntry>()
                .HasOne<Commitment>().WithMany().HasForeignKey(x => x.CommitmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CommitmentLedgerEntry_Commitment");
            modelBuilder.Entity<JournalLine>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_JournalLines_Amounts",
                    "\"Debit\" >= 0 AND \"Credit\" >= 0 AND NOT (\"Debit\" > 0 AND \"Credit\" > 0)");
                t.HasCheckConstraint("CK_JournalLines_ExchangeRate", "\"ExchangeRate\" > 0");
            });

            // ---- Relationships (delete behaviour Restrict to protect financial history) ----
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_CashSourceReconciliationLine_Amounts",
                    "(\"IsExcluded\" = TRUE AND \"BudgetExecutionActualId\" IS NULL AND \"AllocatedAmount\" = 0 AND length(trim(\"ExclusionReason\")) > 0) OR (\"IsExcluded\" = FALSE AND \"BudgetExecutionActualId\" IS NOT NULL AND \"AllocatedAmount\" > 0 AND \"ExclusionReason\" IS NULL)");
                t.HasCheckConstraint("CK_CashSourceReconciliationLine_SourceAmount", "\"SourceAmount\" > 0");
            });
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasOne<PublicSectorCashSourceSubmission>().WithMany()
                .HasForeignKey(x => x.CashSourceSubmissionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_CashSourceReconciliationLine_Submission");
            modelBuilder.Entity<PublicSectorCashSourceReconciliationLine>()
                .HasOne<PublicSectorBudgetExecutionActual>().WithMany()
                .HasForeignKey(x => x.BudgetExecutionActualId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_CashSourceReconciliationLine_Actual");

            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ExpectedCashSourceRegisterAttestation_Count", "\"ExpectedSourceCount\" > 0");
            });
            modelBuilder.Entity<PublicSectorExpectedCashSourceRegisterAttestation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany()
                .HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ExpectedCashSourceRegisterAttestation_BudgetVersion");

            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_PublicSectorBudgetVarianceExplanation_Amount", "\"VarianceAmount\" <> 0");
            });
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany()
                .HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetVarianceExplanation_BudgetVersion");
            modelBuilder.Entity<PublicSectorBudgetVarianceExplanation>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany()
                .HasForeignKey(x => x.BudgetVersionLineId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetVarianceExplanation_BudgetLine");

            modelBuilder.Entity<JournalEntry>()
                .HasMany(j => j.Lines)
                .WithOne(l => l.JournalEntry!)
                .HasForeignKey(l => l.JournalEntryId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ArInvoice>()
                .HasMany(i => i.Lines)
                .WithOne()
                .HasForeignKey(l => l.ArInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ApInvoice>()
                .HasMany(i => i.Lines)
                .WithOne()
                .HasForeignKey(l => l.ApInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<BomHeader>()
                .HasMany(b => b.Lines)
                .WithOne()
                .HasForeignKey(l => l.BomHeaderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<PurchaseOrder>()
                .Property(p => p.Currency).HasMaxLength(3);
            modelBuilder.Entity<PurchaseOrder>()
                .HasMany(p => p.Lines)
                .WithOne()
                .HasForeignKey(l => l.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SalesOrder>()
                .HasMany(o => o.Lines)
                .WithOne()
                .HasForeignKey(l => l.SalesOrderId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Vendor>().Property(v => v.IsBlacklisted).HasDefaultValue(false);
            modelBuilder.Entity<PayrollRun>().Property(p => p.Currency).HasDefaultValue("USD");
            modelBuilder.Entity<PayrollRun>()
                .HasMany(p => p.Lines)
                .WithOne()
                .HasForeignKey(l => l.PayrollRunId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Project>()
                .HasMany(p => p.Tasks)
                .WithOne()
                .HasForeignKey(t => t.ProjectId)
                .OnDelete(DeleteBehavior.Cascade);

            // ---- Global tenant-isolation query filters (mirrors PostgreSQL RLS) ----
            ApplyTenantFilter<OrganisationalBranch>(modelBuilder);
            ApplyTenantFilter<CompanyMembership>(modelBuilder);
            ApplyTenantFilter<Role>(modelBuilder);
            modelBuilder.Entity<User>().HasQueryFilter(u => CurrentCompanyId != null &&
                (u.CompanyId == CurrentCompanyId || (CurrentUserId != null && CompanyMemberships.Any(m =>
                    m.UserId == u.Id && m.CompanyId == CurrentCompanyId && m.IsActive &&
                    (!m.ValidFrom.HasValue || m.ValidFrom <= DateTime.UtcNow) &&
                    (!m.ValidTo.HasValue || m.ValidTo > DateTime.UtcNow)))));
            ApplyTenantFilter<AuditLogEntry>(modelBuilder);
            ApplyTenantFilter<WorkflowRequest>(modelBuilder);
            ApplyTenantFilter<WorkflowApproval>(modelBuilder);
            ApplyTenantFilter<GlAccount>(modelBuilder);
            ApplyTenantFilter<AccountingPeriod>(modelBuilder);
            ApplyTenantFilter<CostCentre>(modelBuilder);
            ApplyTenantFilter<StatisticalAccount>(modelBuilder);
            ApplyTenantFilter<JournalEntry>(modelBuilder);
            // JournalLine has no direct company key; enforce its required parent scope.
            // This also protects direct DbSet queries, not only Include() navigation paths.
            modelBuilder.Entity<JournalLine>().HasQueryFilter(line =>
                CurrentCompanyId != null &&
                line.JournalEntry != null &&
                line.JournalEntry.CompanyId == CurrentCompanyId);
            ApplyTenantFilter<ExchangeRate>(modelBuilder);
            ApplyTenantFilter<TaxCode>(modelBuilder);
            ApplyTenantFilter<TaxAccountMapping>(modelBuilder);
            ApplyTenantFilter<InvoiceTaxComponent>(modelBuilder);
            ApplyTenantFilter<PayeTaxBand>(modelBuilder);
            ApplyTenantFilter<Customer>(modelBuilder);
            ApplyTenantFilter<ArInvoice>(modelBuilder);
            ApplyTenantFilter<ArReceipt>(modelBuilder);
            ApplyTenantFilter<Supplier>(modelBuilder);
            ApplyTenantFilter<ApInvoice>(modelBuilder);
            ApplyTenantFilter<ApPayment>(modelBuilder);
            ApplyTenantFilter<ZimbabweDswtWithholdingRecord>(modelBuilder);
            ApplyTenantFilter<BankAccount>(modelBuilder);
            ApplyTenantFilter<BankTransaction>(modelBuilder);
            ApplyTenantFilter<Warehouse>(modelBuilder);
            ApplyTenantFilter<InventoryItem>(modelBuilder);
            ApplyTenantFilter<InventoryCostLayer>(modelBuilder);
            ApplyTenantFilter<InventoryMovement>(modelBuilder);
            ApplyTenantFilter<AssetCategory>(modelBuilder);
            ApplyTenantFilter<FixedAsset>(modelBuilder);
            ApplyTenantFilter<DepreciationEntry>(modelBuilder);
            ApplyTenantFilter<Department>(modelBuilder);
            ApplyTenantFilter<Employee>(modelBuilder);
            ApplyTenantFilter<PayrollRun>(modelBuilder);
            ApplyTenantFilter<LeaveRequest>(modelBuilder);
            ApplyTenantFilter<Vendor>(modelBuilder);
            ApplyTenantFilter<PurchaseOrder>(modelBuilder);
            ApplyTenantFilter<GoodsReceipt>(modelBuilder);
            ApplyTenantFilter<CrmLead>(modelBuilder);
            ApplyTenantFilter<SalesOrder>(modelBuilder);
            ApplyTenantFilter<BomHeader>(modelBuilder);
            ApplyTenantFilter<WorkOrder>(modelBuilder);
            ApplyTenantFilter<Project>(modelBuilder);
            ApplyTenantFilter<ProjectTask>(modelBuilder);
            ApplyTenantFilter<Timesheet>(modelBuilder);
            ApplyTenantFilter<Segment>(modelBuilder);
            ApplyTenantFilter<DividendDeclaration>(modelBuilder);
            ApplyTenantFilter<FinancialStatementNote>(modelBuilder);
            ApplyTenantFilter<ApprovalChain>(modelBuilder);
            ApplyTenantFilter<FdmsSubmission>(modelBuilder);
            ApplyTenantFilter<InterCompanyRule>(modelBuilder);
            ApplyTenantFilter<IntercompanyTransaction>(modelBuilder);
            ApplyTenantFilter<NettingBatch>(modelBuilder);
            ApplyTenantFilter<FundCentre>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetAllocation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVersion>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVersionLine>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetReconciliation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetExecutionActual>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashPeriodAttestation>(modelBuilder);
            ApplyTenantFilter<PublicSectorExpectedCashSource>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashSourceSubmission>(modelBuilder);
            ApplyTenantFilter<PublicSectorCashSourceReconciliationLine>(modelBuilder);
            ApplyTenantFilter<PublicSectorExpectedCashSourceRegisterAttestation>(modelBuilder);
            ApplyTenantFilter<PublicSectorBudgetVarianceExplanation>(modelBuilder);
            ApplyTenantFilter<PublicSectorTaxBudgetPolicy>(modelBuilder);
            ApplyTenantFilter<SettlementComponentAllocation>(modelBuilder);
            ApplyTenantFilter<Commitment>(modelBuilder);
            ApplyTenantFilter<CommitmentLedgerEntry>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionPolicy>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionMapping>(modelBuilder);
            ApplyTenantFilter<ModifiedCashRecognitionLedgerEvent>(modelBuilder);
            ApplyTenantFilter<BankStatementImportBatch>(modelBuilder);
            ApplyTenantFilter<BankStatementImportedTransaction>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookImportBatch>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookImportedTransaction>(modelBuilder);
            ApplyTenantFilter<ExternalCashbookTransferPair>(modelBuilder);
            ApplyTenantFilter<TenderNotice>(modelBuilder);
            ApplyTenantFilter<ProcurementLifecycleEvent>(modelBuilder);
            ApplyTenantFilter<AssetVerificationBatch>(modelBuilder);
            ApplyTenantFilter<AssetRevaluation>(modelBuilder);
            ApplyTenantFilter<Grant>(modelBuilder);
            ApplyTenantFilter<SubAward>(modelBuilder);
            ApplyTenantFilter<Beneficiary>(modelBuilder);
            ApplyTenantFilter<Distribution>(modelBuilder);
            ApplyTenantFilter<GrantCloseoutChecklist>(modelBuilder);
            ApplyTenantFilter<TenderBid>(modelBuilder);
            ApplyTenantFilter<ExceptionItem>(modelBuilder);
            ApplyTenantFilter<IdempotencyRecord>(modelBuilder);
            ApplyTenantFilter<RefreshToken>(modelBuilder);
            ApplyTenantFilter<MfaRecoveryCode>(modelBuilder);
            ApplyTenantFilter<CompanySetting>(modelBuilder);
            ApplyTenantFilter<SoDConflictRule>(modelBuilder);
            ApplyTenantFilter<ApprovalDelegation>(modelBuilder);
            ApplyTenantFilter<ApprovalMatrixTier>(modelBuilder);
            ApplyTenantFilter<MaterialityConfiguration>(modelBuilder);
            ApplyTenantFilter<ControlException>(modelBuilder);
            ApplyTenantFilter<AccountingPolicyVersion>(modelBuilder);
            ApplyTenantFilter<AccrualSchedule>(modelBuilder);
            ApplyTenantFilter<PrepaymentSchedule>(modelBuilder);
            ApplyTenantFilter<RevenueContract>(modelBuilder);
            ApplyTenantFilter<ImpairmentAssessment>(modelBuilder);
            ApplyTenantFilter<InventoryNrvAssessment>(modelBuilder);
            ApplyTenantFilter<EclLossRate>(modelBuilder);
            ApplyTenantFilter<EclProvisionRun>(modelBuilder);
            ApplyTenantFilter<CreditLimitOverride>(modelBuilder);
            ApplyTenantFilter<ArCreditNote>(modelBuilder);
            ApplyTenantFilter<ApPaymentRun>(modelBuilder);
            ApplyTenantFilter<SupplierBankChange>(modelBuilder);
            ApplyTenantFilter<BankReconciliation>(modelBuilder);
            ApplyTenantFilter<PettyCashFund>(modelBuilder);
            ApplyTenantFilter<PettyCashVoucher>(modelBuilder);
            ApplyTenantFilter<ReconciliationRun>(modelBuilder);
            ApplyTenantFilter<PeriodCloseTask>(modelBuilder);
            ApplyTenantFilter<AuditEvidenceReference>(modelBuilder);
            ApplyTenantFilter<ControlTestResult>(modelBuilder);
            ApplyTenantFilter<JobExecution>(modelBuilder);
            ApplyTenantFilter<StatutoryRate>(modelBuilder);
            ApplyTenantFilter<IntegrationEndpoint>(modelBuilder);
            ApplyTenantFilter<IntegrationMessage>(modelBuilder);

            // ---- Controls & automation: relationships and integrity indexes ----
            // Existing rows must keep working after the migration: accounts stay postable, existing invoices need no match.
            // (EF Core 8 sends an explicit false even when the column default is true.)
            modelBuilder.Entity<GlAccount>().Property(a => a.IsMonetary).HasDefaultValue(false);
            modelBuilder.Entity<GlAccount>().Property(a => a.IsPostable).HasDefaultValue(true);
            modelBuilder.Entity<ApInvoice>().Property(i => i.MatchStatus).HasDefaultValue("NotRequired");
            modelBuilder.Entity<IdempotencyRecord>().HasIndex(r => new { r.CompanyId, r.Scope, r.Key }).IsUnique();
            modelBuilder.Entity<RefreshToken>().HasIndex(r => r.TokenHash).IsUnique();
            modelBuilder.Entity<RefreshToken>().HasIndex(r => new { r.UserId, r.FamilyId });
            modelBuilder.Entity<MfaRecoveryCode>().HasIndex(r => new { r.UserId, r.CodeHash });
            modelBuilder.Entity<CompanySetting>().HasIndex(r => new { r.CompanyId, r.Key }).IsUnique();
            modelBuilder.Entity<ControlException>().HasIndex(r => new { r.CompanyId, r.Fingerprint }).IsUnique();
            modelBuilder.Entity<ControlException>().HasIndex(r => new { r.CompanyId, r.Status, r.Severity });
            modelBuilder.Entity<MaterialityConfiguration>().HasIndex(r => new { r.CompanyId, r.Version }).IsUnique();
            modelBuilder.Entity<AccountingPolicyVersion>().HasIndex(r => new { r.CompanyId, r.Area, r.Version }).IsUnique();
            modelBuilder.Entity<ApprovalMatrixTier>().HasIndex(r => new { r.CompanyId, r.EntityType, r.UpToAmount });
            modelBuilder.Entity<ApprovalDelegation>().HasIndex(r => new { r.CompanyId, r.DelegateUserId, r.ValidTo });
            modelBuilder.Entity<JobExecution>().HasIndex(r => new { r.CompanyId, r.JobCode, r.RunKey }).IsUnique();
            modelBuilder.Entity<IntegrationMessage>().HasIndex(r => new { r.CompanyId, r.Provider, r.ExternalRef }).IsUnique();
            modelBuilder.Entity<IntegrationMessage>().HasIndex(r => new { r.Status, r.NextAttemptAt });
            modelBuilder.Entity<RevenueContract>().HasIndex(r => new { r.CompanyId, r.ContractNo }).IsUnique();
            modelBuilder.Entity<ArCreditNote>().HasIndex(r => new { r.CompanyId, r.CreditNoteNo }).IsUnique();
            modelBuilder.Entity<ApPaymentRun>().HasIndex(r => new { r.CompanyId, r.RunNo }).IsUnique();
            modelBuilder.Entity<ReconciliationRun>().HasIndex(r => new { r.CompanyId, r.Area, r.AsOfDate });
            modelBuilder.Entity<PeriodCloseTask>().HasIndex(r => new { r.CompanyId, r.PeriodId, r.Code }).IsUnique();
            modelBuilder.Entity<AuditEvidenceReference>().HasIndex(r => new { r.CompanyId, r.EntityType, r.EntityId });
            modelBuilder.Entity<StatutoryRate>().HasIndex(r => new { r.CompanyId, r.Code, r.EffectiveFrom });
            modelBuilder.Entity<EclLossRate>().HasIndex(r => new { r.CompanyId, r.FromDays });
            // Duplicate supplier invoices are refused by the database too (cancelled invoices free the number).
            modelBuilder.Entity<ApInvoice>().HasIndex(i => new { i.CompanyId, i.SupplierId, i.SupplierInvoiceNo })
                .IsUnique().HasFilter("\"SupplierInvoiceNo\" IS NOT NULL AND \"Status\" <> 4");

            modelBuilder.Entity<PrepaymentSchedule>().HasMany(p => p.Lines).WithOne().HasForeignKey(l => l.PrepaymentScheduleId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<RevenueContract>().HasMany(c => c.Obligations).WithOne().HasForeignKey(o => o.RevenueContractId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PerformanceObligation>().HasMany(o => o.Schedule).WithOne().HasForeignKey(l => l.PerformanceObligationId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<ApPaymentRun>().HasMany(r => r.Items).WithOne().HasForeignKey(i => i.ApPaymentRunId).OnDelete(DeleteBehavior.Cascade);

            // ---- Additional relationships for the expanded modules ----
            modelBuilder.Entity<WorkflowRequest>()
                .HasMany(w => w.Approvals)
                .WithOne()
                .HasForeignKey(a => a.WorkflowRequestId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ApprovalChain>()
                .HasMany(c => c.Tiers)
                .WithOne()
                .HasForeignKey(t => t.ApprovalChainId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TenderNotice>()
                .HasMany(t => t.Bids)
                .WithOne()
                .HasForeignKey(b => b.TenderNoticeId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<AssetVerificationBatch>()
                .HasMany(b => b.Scans)
                .WithOne()
                .HasForeignKey(s => s.AssetVerificationBatchId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Grant>()
                .HasMany(g => g.BudgetLines)
                .WithOne()
                .HasForeignKey(l => l.GrantId)
                .OnDelete(DeleteBehavior.Cascade);

            // Unique business keys for the new modules
            modelBuilder.Entity<FundCentre>().HasIndex(f => new { f.CompanyId, f.Code, f.FinancialYear }).IsUnique();
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasIndex(a => new { a.CompanyId, a.FundCentreId, a.GlAccountId, a.CostCentreId, a.FinancialYear })
                .IsUnique().HasFilter("\"CostCentreId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetAllocation_Dimension");
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasIndex(a => new { a.CompanyId, a.FundCentreId, a.GlAccountId, a.FinancialYear })
                .IsUnique().HasFilter("\"CostCentreId\" IS NULL")
                .HasDatabaseName("UX_PublicSectorBudgetAllocation_Unassigned");
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetAllocations_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .HasIndex(x => new { x.CompanyId, x.FinancialYear, x.Kind, x.VersionNumber }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetVersion_Sequence");
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_Sequence", "\"VersionNumber\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetVersion>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersion_AmendmentNature",
                    "\"AmendmentNature\" IS NULL OR \"AmendmentNature\" IN (0, 1, 2)"));
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.LineNumber }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetVersionLine_Number");
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetVersionLine_Amount", "\"Amount\" >= 0"));
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<PublicSectorBudgetVersion>().WithMany(x => x.Lines).HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Cascade);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(x => x.GlAccountId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetVersionLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ArInvoiceLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<ApInvoiceLine>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(x => x.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.StatementPeriodStart, x.StatementPeriodEnd, x.StatementEntityScope, x.Type, x.StatementSection, x.SourceFingerprint }).IsUnique()
                .HasDatabaseName("UX_PublicSectorBudgetRecon_SourceScope");
            modelBuilder.Entity<PublicSectorBudgetReconciliation>().Property(x => x.SourceFingerprint).HasMaxLength(128);
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetRecon_StatementPeriod",
                    "\"StatementPeriodStart\" IS NULL OR \"StatementPeriodEnd\" IS NULL OR \"StatementPeriodEnd\" > \"StatementPeriodStart\""));
            modelBuilder.Entity<PublicSectorBudgetReconciliation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetRecon_NonZero",
                    "(\"IsNoDifferenceAttestation\" = TRUE AND \"RevenueAmount\" = 0 AND \"ExpenseAmount\" = 0 AND \"OperatingAmount\" = 0 AND \"InvestingAmount\" = 0 AND \"FinancingAmount\" = 0) OR (\"IsNoDifferenceAttestation\" = FALSE AND (\"RevenueAmount\" <> 0 OR \"ExpenseAmount\" <> 0 OR \"OperatingAmount\" <> 0 OR \"InvestingAmount\" <> 0 OR \"FinancingAmount\" <> 0))"));
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>().Property(x => x.PolicyReference).HasMaxLength(160);
            modelBuilder.Entity<ModifiedCashRecognitionMapping>().Property(x => x.SourceEventKind).HasMaxLength(80);
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>().Property(x => x.SourceEventKind).HasMaxLength(80);
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>().Property(x => x.EvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.VersionNumber }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashPolicy_Version");
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Period",
                    "\"EffectiveTo\" IS NULL OR \"EffectiveTo\" > \"EffectiveFrom\""))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_ReportingPeriod",
                    "\"ReportingPeriodEnd\" > \"ReportingPeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Window", "\"PostPeriodRecognitionWindowDays\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashPolicy_Version", "\"VersionNumber\" > 0"));
            modelBuilder.Entity<ModifiedCashRecognitionPolicy>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashPolicy_BudgetVersion");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasIndex(x => new { x.CompanyId, x.PolicyId, x.SourceEventKind }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashMapping_EventKind");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasOne<ModifiedCashRecognitionPolicy>().WithMany().HasForeignKey(x => x.PolicyId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashMapping_Policy");
            modelBuilder.Entity<ModifiedCashRecognitionMapping>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany().HasForeignKey(x => x.BudgetVersionLineId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashMapping_BudgetLine");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => new { x.CompanyId, x.SourceEventId, x.EventKind }).IsUnique()
                .HasDatabaseName("UX_ModifiedCashLedger_SourceEvent");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => x.OriginalEventId).IsUnique().HasFilter("\"OriginalEventId\" IS NOT NULL AND \"EventKind\" = 2")
                .HasDatabaseName("UX_ModifiedCashLedger_OneReversal");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasIndex(x => new { x.CompanyId, x.CommitmentId, x.Status, x.EventDate })
                .HasDatabaseName("IX_ModifiedCashLedger_CommitmentStatusDate");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .ToTable(t => t.HasCheckConstraint("CK_ModifiedCashLedger_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<ModifiedCashRecognitionPolicy>().WithMany().HasForeignKey(x => x.PolicyId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_Policy");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<Commitment>().WithMany().HasForeignKey(x => x.CommitmentId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_Commitment");
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>()
                .HasIndex(x => new { x.CompanyId, x.GoodsReceiptLineId }).IsUnique()
                .HasDatabaseName("UX_PublicSectorGoodsReceiptAcceptance_Line");
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>().ToTable(t =>
                t.HasCheckConstraint("CK_PublicSectorGoodsReceiptAcceptance_Evidence",
                    "\"AcceptedQuantity\" >= 0 AND \"RejectedQuantity\" >= 0 AND \"AcceptedQuantity\" + \"RejectedQuantity\" > 0 AND length(trim(\"EvidenceReference\")) > 0 AND \"AcceptedBy\" <> '00000000-0000-0000-0000-000000000000'"));
            modelBuilder.Entity<PublicSectorGoodsReceiptAcceptance>()
                .HasOne<GoodsReceiptLine>().WithMany()
                .HasForeignKey(x => x.GoodsReceiptLineId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorGoodsReceiptAcceptance_GoodsReceiptLine");
            modelBuilder.Entity<ModifiedCashRecognitionLedgerEvent>()
                .HasOne<ModifiedCashRecognitionLedgerEvent>().WithMany().HasForeignKey(x => x.OriginalEventId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ModifiedCashLedger_OriginalEvent");

            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.SourceInstitution).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.SourceAccountReference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.StatementReference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.OriginalFileName).HasMaxLength(255);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.MediaType).HasMaxLength(128);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.ParserVersion).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.Sha256).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.AuthenticationEvidenceReference).HasMaxLength(1000);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.AuthenticationProviderCode).HasMaxLength(80);
            modelBuilder.Entity<BankStatementImportBatch>()
                .Property(x => x.ProviderVerifiedSha256).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.StatementReference }).IsUnique()
                .HasDatabaseName("UX_BankStatementBatch_StatementIdentity");
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.PeriodStart, x.PeriodEnd })
                .HasDatabaseName("IX_BankStatementBatch_AccountPeriod");
            modelBuilder.Entity<BankStatementImportBatch>()
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Period", "\"PeriodEnd\" > \"PeriodStart\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_ByteLength", "\"ByteLength\" > 0 AND octet_length(\"OriginalBytes\") = \"ByteLength\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Totals",
                    "\"TotalDebits\" >= 0 AND \"TotalCredits\" >= 0 AND \"TransactionCount\" >= 0"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Balance",
                    "\"OpeningBalance\" + \"TotalCredits\" - \"TotalDebits\" = \"ClosingBalance\""))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Authentication",
                    "(\"Status\" = 0 AND \"AuthenticationMethod\" = 0 AND \"AuthenticatedBy\" IS NULL AND \"AuthenticatedAt\" IS NULL AND \"AuthenticationEvidenceReference\" IS NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" = 1 AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND \"AuthenticationProviderCode\" IS NULL AND \"ProviderVerifiedSha256\" IS NULL) OR (\"Status\" IN (1,2) AND \"AuthenticationMethod\" IN (2,3) AND \"AuthenticatedBy\" IS NOT NULL AND \"AuthenticatedAt\" IS NOT NULL AND \"AuthenticationEvidenceReference\" IS NOT NULL AND length(trim(\"AuthenticationProviderCode\")) > 0 AND \"ProviderVerifiedSha256\" = \"Sha256\") OR \"Status\" = 3"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementBatch_Completeness",
                    "(\"Status\" = 2 AND \"CompletenessCertifiedBy\" IS NOT NULL AND \"CompletenessCertifiedAt\" IS NOT NULL) OR (\"Status\" <> 2 AND \"CompletenessCertifiedBy\" IS NULL AND \"CompletenessCertifiedAt\" IS NULL)"));
            modelBuilder.Entity<BankStatementImportBatch>()
                .HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementBatch_BankAccount");

            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.ExternalTransactionId).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Description).HasMaxLength(500);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Reference).HasMaxLength(160);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.Currency).HasMaxLength(3);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.TransactionFingerprint).HasMaxLength(64);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .Property(x => x.ExclusionReason).HasMaxLength(1000);
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.ExternalTransactionId }).IsUnique()
                .HasDatabaseName("UX_BankStatementTransaction_ExternalIdentity");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.BankAccountId, x.TransactionFingerprint }).IsUnique()
                .HasDatabaseName("UX_BankStatementTransaction_Fingerprint");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => x.MatchedBankTransactionId).IsUnique()
                .HasFilter("\"MatchedBankTransactionId\" IS NOT NULL")
                .HasDatabaseName("UX_BankStatementTransaction_MatchedBankTransaction");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasIndex(x => new { x.CompanyId, x.ImportBatchId, x.Status })
                .HasDatabaseName("IX_BankStatementTransaction_BatchStatus");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Amounts",
                    "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_SourceLine", "\"SourceLineNumber\" > 1"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Identity",
                    "length(trim(\"ExternalTransactionId\")) > 0 AND length(\"Currency\") = 3 AND length(\"TransactionFingerprint\") = 64"))
                .ToTable(t => t.HasCheckConstraint("CK_BankStatementTransaction_Review",
                    "(\"Status\" = 0 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 1 AND \"MatchedBankTransactionId\" IS NOT NULL AND \"MatchedBy\" IS NOT NULL AND \"MatchedAt\" IS NOT NULL AND \"ExclusionReason\" IS NULL AND \"ExcludedBy\" IS NULL AND \"ExcludedAt\" IS NULL) OR (\"Status\" = 2 AND \"MatchedBankTransactionId\" IS NULL AND \"MatchedBy\" IS NULL AND \"MatchedAt\" IS NULL AND length(trim(\"ExclusionReason\")) > 0 AND \"ExcludedBy\" IS NOT NULL AND \"ExcludedAt\" IS NOT NULL)"));
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankStatementImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_Batch");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankAccount>().WithMany().HasForeignKey(x => x.BankAccountId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_BankAccount");
            modelBuilder.Entity<BankStatementImportedTransaction>()
                .HasOne<BankTransaction>().WithMany().HasForeignKey(x => x.MatchedBankTransactionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BankStatementTransaction_MatchedBankTransaction");

            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => new { x.CompanyId, x.SourceKind, x.SourceRecordId, x.BudgetVersionLineId })
                .IsUnique().HasFilter("\"ReversalOfId\" IS NULL AND \"Status\" <> 4")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_SourceAllocation");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => x.ReversalOfId).IsUnique()
                .HasFilter("\"ReversalOfId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_OneReversal");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => x.ReversalSourceRecordId).IsUnique()
                .HasFilter("\"ReversalSourceRecordId\" IS NOT NULL")
                .HasDatabaseName("UX_PublicSectorBudgetExecutionActual_ReversalSource");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<ExternalCashbookImportedTransaction>().WithMany()
                .HasForeignKey(x => x.ReversalSourceRecordId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_PublicSectorBudgetExecutionActual_ReversalCashbookSource");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasIndex(x => new { x.BudgetVersionId, x.EffectiveDate });
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_Amount", "\"Amount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_SourceAmount", "\"SourceAmount\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorBudgetExecutionActual_ExchangeRate", "\"ExchangeRateToBudgetCurrency\" > 0"));
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.SourceAmount).HasColumnType("numeric(20,6)");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateToBudgetCurrency).HasColumnType("numeric(20,10)");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateSource).HasMaxLength(100);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ExchangeRateSourceReference).HasMaxLength(500);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .Property(x => x.ReversalReason).HasMaxLength(2000);
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_BudgetVersion");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<PublicSectorBudgetVersionLine>().WithMany().HasForeignKey(x => x.BudgetVersionLineId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_BudgetLine");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(x => x.FundCentreId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_FundCentre");
            modelBuilder.Entity<PublicSectorBudgetExecutionActual>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(x => x.GlAccountId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_BudgetActual_GlAccount");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasIndex(x => x.ExpectedCashSourceId)
                .HasDatabaseName("IX_PublicSectorCashSourceSubmissions_ExpectedCashSourceId");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasIndex(x => new { x.CompanyId, x.ExpectedCashSourceId, x.SubmissionRevision }).IsUnique()
                .HasDatabaseName("UX_PublicSectorCashSourceSubmission_Revision");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Revision", "\"SubmissionRevision\" >= 1"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_RecordCount", "\"RecordCount\" >= 0"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashSourceSubmission_Currency", "char_length(\"Currency\") = 3"));
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasOne<PublicSectorExpectedCashSource>().WithMany().HasForeignKey(x => x.ExpectedCashSourceId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashSourceSubmission_ExpectedSource");
            modelBuilder.Entity<PublicSectorCashSourceSubmission>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashSourceSubmission_BudgetVersion");
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.SourceKind, x.SourceCode })
                .IsUnique().HasDatabaseName("UX_PublicSectorExpectedCashSource_Key");
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorExpectedCashSource_Period", "\"EffectiveTo\" > \"EffectiveFrom\""));
            modelBuilder.Entity<PublicSectorExpectedCashSource>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ExpectedCashSource_BudgetVersion");
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .HasIndex(x => new { x.CompanyId, x.BudgetVersionId, x.PeriodStart, x.PeriodEnd })
                .IsUnique().HasDatabaseName("UX_PublicSectorCashPeriodAttestation_Period");
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashPeriodAttestation_Period", "\"PeriodEnd\" > \"PeriodStart\""));
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .ToTable(t => t.HasCheckConstraint("CK_PublicSectorCashPeriodAttestation_Counts",
                    "\"ObservedBankTransactionCount\" >= 0 AND \"ObservedArReceiptCount\" >= 0 AND \"ObservedApPaymentCount\" >= 0"));
            modelBuilder.Entity<PublicSectorCashPeriodAttestation>()
                .HasOne<PublicSectorBudgetVersion>().WithMany().HasForeignKey(x => x.BudgetVersionId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_CashPeriodAttestation_BudgetVersion");
            modelBuilder.Entity<ArInvoice>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(a => a.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<FundCentre>().WithMany().HasForeignKey(a => a.FundCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<GlAccount>().WithMany().HasForeignKey(a => a.GlAccountId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<PublicSectorBudgetAllocation>()
                .HasOne<CostCentre>().WithMany().HasForeignKey(a => a.CostCentreId).OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<Grant>().HasIndex(g => new { g.CompanyId, g.GrantNo }).IsUnique();
            modelBuilder.Entity<TenderNotice>().HasIndex(t => new { t.CompanyId, t.TenderNo }).IsUnique();
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasIndex(x => new { x.CompanyId, x.TenderNoticeId, x.Sequence }).IsUnique()
                .HasDatabaseName("UX_ProcurementLifecycleEvent_TenderSequence");
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasIndex(x => new { x.CompanyId, x.TenderNoticeId, x.IdempotencyKey }).IsUnique()
                .HasDatabaseName("UX_ProcurementLifecycleEvent_Idempotency");
            modelBuilder.Entity<ProcurementLifecycleEvent>()
                .HasOne<TenderNotice>().WithMany()
                .HasForeignKey(x => x.TenderNoticeId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("FK_ProcurementLifecycleEvents_TenderNotices");
            modelBuilder.Entity<ProcurementLifecycleEvent>().ToTable(t =>
            {
                t.HasCheckConstraint("CK_ProcurementLifecycleEvent_Sequence", "\"Sequence\" > 0");
                t.HasCheckConstraint("CK_ProcurementLifecycleEvent_Identity",
                    "length(trim(\"EventType\")) > 0 AND length(trim(\"IdempotencyKey\")) > 0 AND length(\"EventHash\") = 64 AND (length(\"PreviousEventHash\") = 0 OR length(\"PreviousEventHash\") = 64)");
            });
            modelBuilder.Entity<Segment>().HasIndex(s => new { s.CompanyId, s.Code }).IsUnique();
        }

        /// <summary>Fail-closed: no tenant context => no rows. See the class remarks.</summary>
        private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantEntity
        {
            modelBuilder.Entity<T>().HasQueryFilter(e => CurrentCompanyId != null && e.CompanyId == CurrentCompanyId);
        }

        // ---------------------------------------------------------------------------------------------
        // UTC normalisation
        // ---------------------------------------------------------------------------------------------
        private static readonly ValueConverter<DateTime, DateTime> UtcConverter =
            new(v => ToUtc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        private static readonly ValueConverter<DateTime?, DateTime?> NullableUtcConverter =
            new(v => v.HasValue ? ToUtc(v.Value) : v, v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

        /// <summary>Unspecified is taken as UTC (calendar date preserved); Local is converted.</summary>
        private static DateTime ToUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Utc) return value;
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        // ---------------------------------------------------------------------------------------------
        // SaveChanges: audit stamping + ledger immutability
        // ---------------------------------------------------------------------------------------------
        public override int SaveChanges()
        {
            StampAudit();
            EnforceLedgerImmutability();
            return base.SaveChanges();
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            StampAudit();
            EnforceLedgerImmutability();   // a violation surfaces through the returned Task, like any other save failure
            return await base.SaveChangesAsync(cancellationToken);
        }

        private void StampAudit()
        {
            var now = DateTime.UtcNow;
            foreach (var entry in ChangeTracker.Entries<BaseEntity>())
            {
                if (entry.State == EntityState.Added && entry.Entity.CreatedBy == null && CurrentUserId != null)
                {
                    entry.Entity.CreatedBy = CurrentUserId;
                }
                else if (entry.State == EntityState.Modified)
                {
                    entry.Entity.UpdatedAt = now;
                    if (CurrentUserId != null) entry.Entity.UpdatedBy = CurrentUserId;
                }
            }
        }

        private static readonly HashSet<string> PostedJournalMutableProperties =
            new() { nameof(JournalEntry.Status), nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };

        /// <summary>
        /// Posted history is append-only: journal lines never change once written, a posted journal may only
        /// move Posted -> Reversed (nothing else on it may be edited or deleted), and audit-log rows are never
        /// modified or removed. Errors in posted entries are corrected by reversal, not by editing
        /// (design document: "no silent edits to posted records").
        /// </summary>
        private void EnforceLedgerImmutability()
        {
            foreach (var entry in ChangeTracker.Entries<InvoiceTaxComponent>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Posted invoice tax-component provenance is immutable.");
            }
            foreach (var entry in ChangeTracker.Entries<SettlementComponentAllocation>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Cash settlement component allocations are immutable; correct them through reversal and replacement.");
            }
            foreach (var entry in ChangeTracker.Entries<TaxAccountMapping>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == TaxConfigurationStatus.Approved)
                    throw new InvalidOperationException("Approved tax-account mappings are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorTaxBudgetPolicy>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted &&
                    entry.Property(x => x.Status).OriginalValue == TaxConfigurationStatus.Approved)
                    throw new InvalidOperationException("Approved tax budget policies are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorBudgetReconciliation>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == PublicSectorBudgetReconciliationStatus.Approved)
                    throw new InvalidOperationException("Approved IPSAS 24 reconciliations are immutable. Reject and replace them using current source evidence.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionPolicy>())
            {
                if ((entry.State is EntityState.Modified or EntityState.Deleted) &&
                    entry.Property(x => x.Status).OriginalValue == ModifiedCashRecognitionPolicyStatus.Approved)
                    throw new InvalidOperationException("Approved modified-cash recognition policies are immutable. Create a new effective-dated version.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionMapping>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Modified-cash recognition mappings are immutable; create a new policy version.");
            }
            foreach (var entry in ChangeTracker.Entries<ModifiedCashRecognitionLedgerEvent>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted &&
                    entry.Property(x => x.Status).OriginalValue == ModifiedCashLedgerEventStatus.Certified)
                    throw new InvalidOperationException("Certified modified-cash ledger events are immutable; correct them through a separately certified reversal.");
            }
            foreach (var entry in ChangeTracker.Entries<PublicSectorGoodsReceiptAcceptance>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Independent goods-receipt acceptance evidence is immutable and cannot be amended or deleted.");
            }

            foreach (var entry in ChangeTracker.Entries<BankStatementImportBatch>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Original bank statement files and import batches are retained and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(BankStatementImportBatch.AuthenticationMethod),
                        nameof(BankStatementImportBatch.AuthenticationEvidenceReference),
                        nameof(BankStatementImportBatch.AuthenticationProviderCode),
                        nameof(BankStatementImportBatch.ProviderVerifiedSha256),
                        nameof(BankStatementImportBatch.AuthenticationWorkflowId),
                        nameof(BankStatementImportBatch.AuthenticatedBy),
                        nameof(BankStatementImportBatch.AuthenticatedAt),
                        nameof(BankStatementImportBatch.Status),
                        nameof(BankStatementImportBatch.CompletenessCertifiedBy),
                        nameof(BankStatementImportBatch.CompletenessCertifiedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Original bank statement bytes, digest and source metadata are immutable.");
                }
            }
            foreach (var entry in ChangeTracker.Entries<BankStatementImportedTransaction>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Imported bank statement transactions cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(BankStatementImportedTransaction.Status),
                        nameof(BankStatementImportedTransaction.MatchedBankTransactionId),
                        nameof(BankStatementImportedTransaction.MatchedBy),
                        nameof(BankStatementImportedTransaction.MatchedAt),
                        nameof(BankStatementImportedTransaction.ExclusionReason),
                        nameof(BankStatementImportedTransaction.ExcludedBy),
                        nameof(BankStatementImportedTransaction.ExcludedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Imported bank statement transaction source data is immutable.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<PublicSectorExpectedCashSource>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Expected cash-source registrations are retained as audit evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified &&
                    entry.Property(x => x.Status).OriginalValue == "Approved" &&
                    entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                    throw new InvalidOperationException("Approved expected cash-source registrations are immutable. Create a new effective-dated registration revision.");
            }

            foreach (var entry in ChangeTracker.Entries<ExternalCashbookImportBatch>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Original external cashbook files and import batches are retained and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookImportBatch.ReviewWorkflowId),
                        nameof(ExternalCashbookImportBatch.IndependentEvidenceReference),
                        nameof(ExternalCashbookImportBatch.IndependentlyReviewedBy),
                        nameof(ExternalCashbookImportBatch.IndependentlyReviewedAt),
                        nameof(ExternalCashbookImportBatch.Status),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Property(x => x.Status).OriginalValue != ExternalCashbookImportStatus.PendingIndependentReview &&
                        entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                        throw new InvalidOperationException("An authenticated or rejected external cashbook batch is terminal and cannot be changed.");
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Original external cashbook bytes, digest, source identity, period and control totals are immutable.");
                }
            }
            foreach (var entry in ChangeTracker.Entries<ExternalCashbookImportedTransaction>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Imported external cashbook transaction rows cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookImportedTransaction.Status),
                        nameof(ExternalCashbookImportedTransaction.MatchedBankTransactionId),
                        nameof(ExternalCashbookImportedTransaction.MatchedArReceiptId),
                        nameof(ExternalCashbookImportedTransaction.MatchedApPaymentId),
                        nameof(ExternalCashbookImportedTransaction.MatchedBy),
                        nameof(ExternalCashbookImportedTransaction.MatchedAt),
                        nameof(ExternalCashbookImportedTransaction.ExclusionReason),
                        nameof(ExternalCashbookImportedTransaction.ExcludedBy),
                        nameof(ExternalCashbookImportedTransaction.ExcludedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Property(x => x.Status).OriginalValue != ExternalCashbookTransactionStatus.Imported &&
                        entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not (nameof(BaseEntity.UpdatedAt) or nameof(BaseEntity.UpdatedBy))))
                        throw new InvalidOperationException("A matched or excluded external cashbook transaction is terminal and cannot be changed.");
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Imported external cashbook transaction source data is immutable.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<ExternalCashbookTransferPair>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Cashbook transfer-pair decisions are retained as audit evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ExternalCashbookTransferPair.Status),
                        nameof(ExternalCashbookTransferPair.ApprovedBy),
                        nameof(ExternalCashbookTransferPair.ApprovedAt),
                        nameof(ExternalCashbookTransferPair.RejectedBy),
                        nameof(ExternalCashbookTransferPair.RejectedAt),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("Cashbook transfer-pair source links, transfer identity and proposal evidence are immutable.");
                    var original = entry.Property(x => x.Status).OriginalValue;
                    var current = entry.Property(x => x.Status).CurrentValue;
                    if (original != ExternalCashbookTransferPairStatus.PendingApproval ||
                        current is not (ExternalCashbookTransferPairStatus.Approved or ExternalCashbookTransferPairStatus.Rejected))
                        throw new InvalidOperationException("A cashbook transfer pair permits only one terminal decision from PendingApproval.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<JournalLine>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("Journal lines are immutable. Correct a posted entry by reversing it.");
            }

            foreach (var entry in ChangeTracker.Entries<AuditLogEntry>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("The audit log is append-only and cannot be changed or deleted.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweDswtFiling>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("DSWT filing snapshots and their evidence cannot be deleted.");
                if (entry.State != EntityState.Modified) continue;

                var allowed = new HashSet<string>
                {
                    nameof(ZimbabweDswtFiling.Status),
                    nameof(ZimbabweDswtFiling.SubmittedAt), nameof(ZimbabweDswtFiling.SubmittedBy),
                    nameof(ZimbabweDswtFiling.SubmissionReference), nameof(ZimbabweDswtFiling.SubmissionEvidenceReference),
                    nameof(ZimbabweDswtFiling.AcknowledgedAt), nameof(ZimbabweDswtFiling.AcknowledgementReference),
                    nameof(ZimbabweDswtFiling.AcknowledgementEvidenceReference),
                    nameof(ZimbabweDswtFiling.PaymentConfirmedAt), nameof(ZimbabweDswtFiling.PaymentReference),
                    nameof(ZimbabweDswtFiling.PaymentAmount), nameof(ZimbabweDswtFiling.PaymentCurrency),
                    nameof(ZimbabweDswtFiling.PaymentEvidenceReference),
                    nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                };
                if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                    throw new InvalidOperationException("The DSWT return payload, hash and identity are immutable after preparation.");

                var original = entry.Property(x => x.Status).OriginalValue;
                var current = entry.Property(x => x.Status).CurrentValue;
                var expectedChanges = new HashSet<string> { nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };
                var validTransition =
                    (original == ZimbabweDswtFilingStatus.Prepared && current == ZimbabweDswtFilingStatus.Submitted) ||
                    (original == ZimbabweDswtFilingStatus.Submitted &&
                        current is ZimbabweDswtFilingStatus.Acknowledged or ZimbabweDswtFilingStatus.Rejected) ||
                    (original == ZimbabweDswtFilingStatus.Acknowledged && current == ZimbabweDswtFilingStatus.PaymentConfirmed);
                if (original == ZimbabweDswtFilingStatus.Prepared && current == ZimbabweDswtFilingStatus.Submitted)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.SubmittedAt), nameof(ZimbabweDswtFiling.SubmittedBy),
                        nameof(ZimbabweDswtFiling.SubmissionReference), nameof(ZimbabweDswtFiling.SubmissionEvidenceReference), nameof(ZimbabweDswtFiling.Status) });
                else if (original == ZimbabweDswtFilingStatus.Submitted &&
                    current is ZimbabweDswtFilingStatus.Acknowledged or ZimbabweDswtFilingStatus.Rejected)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.AcknowledgedAt), nameof(ZimbabweDswtFiling.AcknowledgementReference),
                        nameof(ZimbabweDswtFiling.AcknowledgementEvidenceReference), nameof(ZimbabweDswtFiling.Status) });
                else if (original == ZimbabweDswtFilingStatus.Acknowledged && current == ZimbabweDswtFilingStatus.PaymentConfirmed)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweDswtFiling.PaymentConfirmedAt), nameof(ZimbabweDswtFiling.PaymentReference),
                        nameof(ZimbabweDswtFiling.PaymentAmount), nameof(ZimbabweDswtFiling.PaymentCurrency),
                        nameof(ZimbabweDswtFiling.PaymentEvidenceReference), nameof(ZimbabweDswtFiling.Status) });

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name);
                if (!validTransition || changed.Any(name => !expectedChanges.Contains(name)))
                    throw new InvalidOperationException(
                        $"A DSWT filing cannot move from {original} to {current} or alter evidence outside its permitted transition.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceOperator>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Foreign ECOT operator profiles are retained as statutory evidence and cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var allowed = new HashSet<string>
                    {
                        nameof(ZimbabweElectronicCommerceOperator.OperatorTin),
                        nameof(ZimbabweElectronicCommerceOperator.ResidentRepresentativeName),
                        nameof(ZimbabweElectronicCommerceOperator.ResidentRepresentativeTin),
                        nameof(ZimbabweElectronicCommerceOperator.RepresentativeCountryCode),
                        nameof(ZimbabweElectronicCommerceOperator.RepresentativeAppointedAt),
                        nameof(ZimbabweElectronicCommerceOperator.AppointmentReference),
                        nameof(ZimbabweElectronicCommerceOperator.AppointmentEvidenceReference),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotifiedAt),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotificationReference),
                        nameof(ZimbabweElectronicCommerceOperator.ZimraNotificationEvidenceReference),
                        nameof(ZimbabweElectronicCommerceOperator.FirstQualifyingRevenueDate),
                        nameof(ZimbabweElectronicCommerceOperator.Status),
                        nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                    };
                    if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                        throw new InvalidOperationException("The foreign operator's legal identity and domicile are immutable; representative and registration evidence must be updated through their governed workflow.");
                }
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceRevenueRecord>())
            {
                if (entry.State is EntityState.Modified or EntityState.Deleted)
                    throw new InvalidOperationException("ECOT revenue evidence is append-only. Correct an erroneous record through a separately evidenced reversal and replacement.");
            }

            foreach (var entry in ChangeTracker.Entries<ZimbabweElectronicCommerceFiling>())
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("ECOT filing snapshots and their evidence cannot be deleted.");
                if (entry.State != EntityState.Modified) continue;

                var allowed = new HashSet<string>
                {
                    nameof(ZimbabweElectronicCommerceFiling.Status),
                    nameof(ZimbabweElectronicCommerceFiling.SubmittedAt), nameof(ZimbabweElectronicCommerceFiling.SubmittedBy),
                    nameof(ZimbabweElectronicCommerceFiling.SubmissionReference), nameof(ZimbabweElectronicCommerceFiling.SubmissionEvidenceReference),
                    nameof(ZimbabweElectronicCommerceFiling.AcknowledgedAt), nameof(ZimbabweElectronicCommerceFiling.AcknowledgementReference),
                    nameof(ZimbabweElectronicCommerceFiling.AcknowledgementEvidenceReference),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentConfirmedAt), nameof(ZimbabweElectronicCommerceFiling.PaymentReference),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentAmount), nameof(ZimbabweElectronicCommerceFiling.PaymentCurrency),
                    nameof(ZimbabweElectronicCommerceFiling.PaymentEvidenceReference),
                    nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy)
                };
                if (entry.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name)))
                    throw new InvalidOperationException("The ECOT return payload, hash and identity are immutable after preparation.");

                var original = entry.Property(x => x.Status).OriginalValue;
                var current = entry.Property(x => x.Status).CurrentValue;
                var paymentOnly = original == current && original != ZimbabweEcotFilingStatus.Rejected &&
                    !entry.Property(x => x.PaymentConfirmedAt).OriginalValue.HasValue &&
                    entry.Property(x => x.PaymentConfirmedAt).CurrentValue.HasValue;
                var expectedChanges = new HashSet<string> { nameof(BaseEntity.UpdatedAt), nameof(BaseEntity.UpdatedBy) };
                var validTransition = paymentOnly ||
                    (original == ZimbabweEcotFilingStatus.Prepared && current == ZimbabweEcotFilingStatus.Submitted) ||
                    (original == ZimbabweEcotFilingStatus.Submitted &&
                        current is ZimbabweEcotFilingStatus.Acknowledged or ZimbabweEcotFilingStatus.Rejected);
                if (original == ZimbabweEcotFilingStatus.Prepared && current == ZimbabweEcotFilingStatus.Submitted)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.SubmittedAt),
                        nameof(ZimbabweElectronicCommerceFiling.SubmittedBy), nameof(ZimbabweElectronicCommerceFiling.SubmissionReference),
                        nameof(ZimbabweElectronicCommerceFiling.SubmissionEvidenceReference), nameof(ZimbabweElectronicCommerceFiling.Status) });
                else if (original == ZimbabweEcotFilingStatus.Submitted &&
                    current is ZimbabweEcotFilingStatus.Acknowledged or ZimbabweEcotFilingStatus.Rejected)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.AcknowledgedAt),
                        nameof(ZimbabweElectronicCommerceFiling.AcknowledgementReference),
                        nameof(ZimbabweElectronicCommerceFiling.AcknowledgementEvidenceReference),
                        nameof(ZimbabweElectronicCommerceFiling.Status) });
                if (paymentOnly)
                    expectedChanges.UnionWith(new[] { nameof(ZimbabweElectronicCommerceFiling.PaymentConfirmedAt),
                        nameof(ZimbabweElectronicCommerceFiling.PaymentReference), nameof(ZimbabweElectronicCommerceFiling.PaymentAmount),
                        nameof(ZimbabweElectronicCommerceFiling.PaymentCurrency), nameof(ZimbabweElectronicCommerceFiling.PaymentEvidenceReference) });

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name);
                if (!validTransition || changed.Any(name => !expectedChanges.Contains(name)))
                    throw new InvalidOperationException($"An ECOT filing cannot move from {original} to {current} or alter evidence outside its permitted transition.");
            }

            foreach (var entry in ChangeTracker.Entries<JournalEntry>())
            {
                if (entry.State is not (EntityState.Modified or EntityState.Deleted)) continue;

                var original = entry.Property(j => j.Status).OriginalValue;
                if (original is not (JournalStatus.Posted or JournalStatus.Reversed)) continue;

                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("A posted journal entry cannot be deleted. Reverse it instead.");

                var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToList();
                if (changed.Any(name => !PostedJournalMutableProperties.Contains(name)))
                    throw new InvalidOperationException("A posted journal entry cannot be edited. Reverse it and post a corrected entry.");

                var current = entry.Property(j => j.Status).CurrentValue;
                var statusChanged = current != original;
                var allowed = !statusChanged || (original == JournalStatus.Posted && current == JournalStatus.Reversed);
                if (!allowed)
                    throw new InvalidOperationException($"A journal entry cannot move from {original} to {current}.");
            }
        }
    }
}
