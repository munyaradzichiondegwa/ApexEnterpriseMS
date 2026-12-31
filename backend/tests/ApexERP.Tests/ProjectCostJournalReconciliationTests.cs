using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectCostJournalReconciliationTests
{
    private static (ProjectCostJournal Record, JournalEntry Journal) ValidEvidence()
    {
        var companyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var debitAccountId = Guid.NewGuid();
        var creditAccountId = Guid.NewGuid();
        var recordId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var costDate = new DateTime(2026, 12, 10);
        var record = new ProjectCostJournal
        {
            Id = recordId, CompanyId = companyId, ProjectId = projectId,
            SourceType = "Timesheet", SourceId = Guid.NewGuid(), CostDate = costDate,
            Amount = 200m, DebitAccountId = debitAccountId, CreditAccountId = creditAccountId,
            Status = "Posted", JournalEntryId = journalId
        };
        var journal = new JournalEntry
        {
            Id = journalId, CompanyId = companyId, EntryNo = "PROJECT-COST-001",
            Reference = $"PROJECT-COST-{recordId:N}", EntryDate = costDate,
            Source = JournalSource.Manual, Status = JournalStatus.Posted,
            Lines = new List<JournalLine>
            {
                new()
                {
                    GlAccountId = debitAccountId, Debit = 200m, Credit = 0m,
                    BaseDebit = 200m, BaseCredit = 0m, Currency = "USD", ExchangeRate = 1m,
                    ProjectId = projectId, Narrative = "Project cost debit"
                },
                new()
                {
                    GlAccountId = creditAccountId, Debit = 0m, Credit = 200m,
                    BaseDebit = 0m, BaseCredit = 200m, Currency = "USD", ExchangeRate = 1m,
                    ProjectId = projectId, Narrative = "Project cost credit"
                }
            }
        };
        return (record, journal);
    }

    [Fact]
    public void Exact_posted_timesheet_project_cost_journal_is_valid_evidence()
    {
        var (record, journal) = ValidEvidence();

        Assert.True(ReconciliationService.IsExactProjectCostJournalSource(
            record, journal, JournalStatus.Posted));
    }

    [Fact]
    public void Project_cost_journal_rejects_amount_mismatch_even_when_journal_balances()
    {
        var (record, journal) = ValidEvidence();
        journal.Lines.First().Debit = 199m;
        journal.Lines.First().BaseDebit = 199m;
        journal.Lines.Last().Credit = 199m;
        journal.Lines.Last().BaseCredit = 199m;

        Assert.False(ReconciliationService.IsExactProjectCostJournalSource(
            record, journal, JournalStatus.Posted));
    }

    [Fact]
    public void Project_cost_journal_rejects_wrong_project_attribution()
    {
        var (record, journal) = ValidEvidence();
        journal.Lines.Last().ProjectId = Guid.NewGuid();

        Assert.False(ReconciliationService.IsExactProjectCostJournalSource(
            record, journal, JournalStatus.Posted));
    }

    [Fact]
    public void Project_cost_journal_rejects_forged_source_reference()
    {
        var (record, journal) = ValidEvidence();
        journal.Reference = "PROJECT-COST-FORGED";

        Assert.False(ReconciliationService.IsExactProjectCostJournalSource(
            record, journal, JournalStatus.Posted));
    }

    [Fact]
    public void Project_cost_journal_rejects_duplicate_debit_legs_without_throwing()
    {
        var (record, journal) = ValidEvidence();
        journal.Lines.Last().GlAccountId = record.DebitAccountId;
        journal.Lines.Last().Debit = 200m;
        journal.Lines.Last().Credit = 0m;
        journal.Lines.Last().BaseDebit = 200m;
        journal.Lines.Last().BaseCredit = 0m;

        Assert.False(ReconciliationService.IsExactProjectCostJournalSource(
            record, journal, JournalStatus.Posted));
    }
}
