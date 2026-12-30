using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class JournalReversalEvidenceTests
{
    private static (JournalEntry Original, JournalEntry Reversal) Pair(bool mixed)
    {
        var company = Guid.NewGuid();
        var original = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = company, Source = JournalSource.AP,
            Reference = "SETTLEMENT", EntryDate = new DateTime(2026, 12, 10),
            Status = JournalStatus.Reversed
        };
        var account = Guid.NewGuid();
        var project = Guid.NewGuid();
        original.Lines = new List<JournalLine>
        {
            new() { GlAccountId = account, Debit = 100m, BaseDebit = 120m, Currency = "USD", ExchangeRate = 1.2m, ProjectId = project },
            new() { GlAccountId = Guid.NewGuid(), Credit = 100m, BaseCredit = 120m, Currency = "USD", ExchangeRate = 1.2m, ProjectId = project }
        };
        if (mixed)
        {
            original.Lines.ElementAt(1).Credit = 120m;
            original.Lines.ElementAt(1).Currency = "EUR";
            original.Lines.ElementAt(1).ExchangeRate = 1m;
        }
        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = company, Source = original.Source,
            Reference = original.Reference, EntryDate = original.EntryDate.AddDays(1),
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = original.Lines.Select(x => new JournalLine
            {
                GlAccountId = x.GlAccountId, Debit = x.Credit, Credit = x.Debit,
                BaseDebit = x.BaseCredit, BaseCredit = x.BaseDebit, Currency = x.Currency,
                ExchangeRate = x.ExchangeRate, ProjectId = x.ProjectId
            }).ToList()
        };
        return (original, reversal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Exact_reversal_accepts_balanced_single_and_mixed_currency_journals(bool mixed)
    {
        var (original, reversal) = Pair(mixed);
        Assert.True(ReconciliationService.JournalReversesExactly(original, reversal));
        reversal.Lines.First().ProjectId = Guid.NewGuid();
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
    }

    [Fact]
    public void Backdated_or_wrong_company_reversal_is_not_evidence()
    {
        var (original, reversal) = Pair(true);
        reversal.EntryDate = original.EntryDate.AddDays(-1);
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
        reversal.EntryDate = original.EntryDate;
        reversal.CompanyId = Guid.NewGuid();
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
    }

    [Fact]
    public void Mixed_currency_reversal_requires_functional_balance()
    {
        var (original, reversal) = Pair(true);
        original.Lines.ElementAt(1).BaseCredit = 119m;
        reversal.Lines.ElementAt(1).BaseDebit = 119m;
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
    }

    [Fact]
    public void Fx_invoice_allocation_reversal_requires_exact_attribution_narrative()
    {
        var (original, reversal) = Pair(false);
        original.Lines.First().Narrative = "ApexERP-FX-INV:invoice-1";
        reversal.Lines.First().Narrative = original.Lines.First().Narrative;

        Assert.True(ReconciliationService.JournalReversesExactly(original, reversal));
        Assert.True(ReconciliationService.JournalReversesExactly(
            original, reversal, requireFxAllocationNarrative: true));

        reversal.Lines.First().Narrative = "ApexERP-FX-INV:invoice-2";
        Assert.True(ReconciliationService.JournalReversesExactly(original, reversal));
        Assert.False(ReconciliationService.JournalReversesExactly(
            original, reversal, requireFxAllocationNarrative: true));

        original.Lines.First().Narrative = null;
        reversal.Lines.First().Narrative = "ApexERP-FX-INV:injected";
        Assert.False(ReconciliationService.JournalReversesExactly(
            original, reversal, requireFxAllocationNarrative: true));
    }

    [Fact]
    public void Exact_reversal_matches_duplicate_accounting_lines_as_a_multiset()
    {
        var (original, reversal) = Pair(false);
        // Duplicate both sides so the journal remains balanced while testing multiplicity.
        foreach (var line in original.Lines.ToList()) original.Lines.Add(line);
        foreach (var line in reversal.Lines.ToList()) reversal.Lines.Add(line);

        Assert.True(ReconciliationService.JournalReversesExactly(original, reversal));

        reversal.Lines.Remove(reversal.Lines.First());
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
    }

    [Fact]
    public void Grant_reversal_requires_grant_attribution_and_source_reference()
    {
        var (original, reversal) = Pair(false);
        Assert.True(ReconciliationService.JournalReversesExactly(original, reversal));
        Assert.False(ReconciliationService.JournalReversesExactly(
            original, reversal, requireGrantDimension: true));

        var grantId = Guid.NewGuid();
        foreach (var line in original.Lines) line.GrantId = grantId;
        foreach (var line in reversal.Lines) line.GrantId = grantId;
        Assert.True(ReconciliationService.JournalReversesExactly(
            original, reversal, requireGrantDimension: true));

        original.Reference = null;
        reversal.Reference = null;
        Assert.False(ReconciliationService.JournalReversesExactly(
            original, reversal, requireGrantDimension: true));
    }

    [Fact]
    public void Reversal_evidence_rejects_nested_originals_and_invalid_functional_carrying_values()
    {
        var (original, reversal) = Pair(false);
        original.ReversalOfId = Guid.NewGuid();
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));

        (original, reversal) = Pair(false);
        original.Lines.First().BaseDebit = 121m;
        original.Lines.ElementAt(1).BaseCredit = 121m;
        reversal.Lines.First().BaseCredit = 121m;
        reversal.Lines.ElementAt(1).BaseDebit = 121m;
        Assert.False(ReconciliationService.JournalReversesExactly(original, reversal));
    }

    [Fact]
    public void Posted_project_source_rejects_any_direct_reversal_sibling()
    {
        var (original, reversal) = Pair(false);
        original.Status = JournalStatus.Posted;
        reversal.Status = JournalStatus.Draft;
        reversal.ReversalOfId = original.Id;

        Assert.True(ReconciliationService.HasExactJournalReversalLifecycle(
            original, Array.Empty<JournalEntry>()));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }));
    }

    [Fact]
    public void Linked_subledger_reversal_must_match_the_only_exact_direct_reversal()
    {
        var (original, reversal) = Pair(false);
        Assert.True(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }, reversal.Id));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }, Guid.NewGuid()));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }, null));

        var extraSibling = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = original.CompanyId, Source = original.Source,
            Reference = original.Reference, EntryDate = original.EntryDate.AddDays(2),
            Status = JournalStatus.Draft, ReversalOfId = original.Id
        };
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal, extraSibling }, reversal.Id));

        (original, reversal) = Pair(false);
        original.Status = JournalStatus.Posted;
        reversal.Status = JournalStatus.Draft;
        reversal.ReversalOfId = original.Id;
        Assert.True(ReconciliationService.HasExactJournalReversalLifecycle(
            original, Array.Empty<JournalEntry>(), null));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, Array.Empty<JournalEntry>(), Guid.NewGuid()));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }, null));
    }

    [Fact]
    public void Reversed_project_source_rejects_extra_nonposted_reversal_siblings()
    {
        var (original, reversal) = Pair(false);
        var draftSibling = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = original.CompanyId, Source = original.Source,
            Reference = original.Reference, EntryDate = original.EntryDate.AddDays(2),
            Status = JournalStatus.Draft, ReversalOfId = original.Id
        };

        Assert.True(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal }));
        Assert.False(ReconciliationService.HasExactJournalReversalLifecycle(
            original, new[] { reversal, draftSibling }));
    }

    [Fact]
    public void Selected_posted_journal_rejects_any_direct_reversal_sibling()
    {
        var (original, reversal) = Pair(false);
        original.Status = JournalStatus.Posted;
        reversal.Status = JournalStatus.Draft;
        reversal.ReversalOfId = original.Id;

        Assert.Empty(ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original }, new[] { original.Id }));
        Assert.Equal(new[] { original.Id },
            ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
                new[] { original, reversal }, new[] { original.Id }));
    }

    [Fact]
    public void Selected_original_rejects_a_cross_company_reversal_sibling()
    {
        var (original, reversal) = Pair(false);
        original.Status = JournalStatus.Posted;
        reversal.CompanyId = Guid.NewGuid();
        reversal.Status = JournalStatus.Draft;
        reversal.ReversalOfId = original.Id;

        Assert.Contains(original.Id, ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal }, new[] { original.Id }));
    }

    [Fact]
    public void Selected_reversed_journal_requires_one_exact_direct_posted_reversal()
    {
        var (original, reversal) = Pair(false);
        Assert.Empty(ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal }, new[] { original.Id, reversal.Id }));

        var draftSibling = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = original.CompanyId, Source = original.Source,
            Reference = original.Reference, EntryDate = original.EntryDate.AddDays(2),
            Status = JournalStatus.Draft, ReversalOfId = original.Id
        };
        Assert.Contains(original.Id, ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal, draftSibling }, new[] { original.Id }));
        Assert.Contains(reversal.Id, ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal, draftSibling }, new[] { reversal.Id }));
    }

    [Fact]
    public void Selected_reversal_requires_its_original_and_cannot_be_non_exact()
    {
        var (original, reversal) = Pair(false);
        Assert.Empty(ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal }, new[] { reversal.Id }));

        var altered = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = original.CompanyId, Source = original.Source,
            Reference = original.Reference, EntryDate = reversal.EntryDate,
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = reversal.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Debit, Credit = line.Credit,
                BaseDebit = line.BaseDebit + 1m, BaseCredit = line.BaseCredit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate
            }).ToList()
        };
        Assert.Contains(altered.Id, ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
            new[] { original, reversal, altered }, new[] { altered.Id }));
    }

    [Fact]
    public void Selected_journal_missing_from_company_population_is_invalid()
    {
        var missing = Guid.NewGuid();
        Assert.Equal(new[] { missing },
            ReconciliationService.FindInvalidSelectedJournalReversalEvidence(
                Array.Empty<JournalEntry>(), new[] { missing }));
    }
}