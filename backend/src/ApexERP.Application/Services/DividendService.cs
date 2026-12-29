using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>Declares and pays dividends, posting the correct double entry at each stage and
    /// feeding both the Statement of Changes in Equity and the Statement of Cash Flows.</summary>
    public class DividendService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly AuditService _audit;

        public DividendService(ApexErpDbContext db, GlPostingService gl, AuditService audit)
        {
            _db = db;
            _gl = gl;
            _audit = audit;
        }

        /// <summary>Dr Retained Earnings, Cr Dividends Payable -- recognises the liability at declaration.</summary>
        public Task<DividendDeclaration> DeclareAsync(Guid companyId, DateTime declarationDate, decimal amount,
            string currency, Guid retainedEarningsAccountId, Guid dividendsPayableAccountId, CancellationToken ct = default,
            DividendRecipientClassification recipientClassification = DividendRecipientClassification.Unclassified,
            Guid? recipientCompanyId = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await ValidateRecipientAsync(companyId, recipientClassification, recipientCompanyId, token);
                if (declarationDate == default || amount <= 0m || string.IsNullOrWhiteSpace(currency))
                    throw new ArgumentException("A valid declaration date, positive amount and currency are required.");
                var normalisedCurrency = JournalValidator.NormaliseCurrency(currency)
                    ?? throw new ArgumentException("A valid three-letter dividend currency is required.");
                var je = await _gl.PostAsync(companyId, declarationDate, JournalSource.Manual, "Dividend declaration", null,
                    new[]
                    {
                        new GlLineRequest(retainedEarningsAccountId, amount, 0m, normalisedCurrency, 1m, null, "Dividend declared"),
                        new GlLineRequest(dividendsPayableAccountId, 0m, amount, normalisedCurrency, 1m, null, "Dividends payable to shareholders")
                    }, token);

                var declaration = new DividendDeclaration
                {
                    CompanyId = companyId, DeclarationDate = declarationDate, Amount = amount,
                    Currency = normalisedCurrency, RecipientClassification = recipientClassification,
                    RecipientCompanyId = recipientCompanyId, DeclarationJournalEntryId = je.Id
                };
                _db.DividendDeclarations.Add(declaration);
                _audit.Record(companyId, _db.CurrentUserId, "Dividend declared", "Equity",
                    nameof(DividendDeclaration), declaration.Id, null, new
                    {
                        declaration.DeclarationDate, declaration.Amount, declaration.Currency,
                        declaration.RecipientClassification, declaration.RecipientCompanyId,
                        declaration.DeclarationJournalEntryId
                    });
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }

        public Task<DividendDeclaration> ClassifyRecipientAsync(Guid companyId, Guid dividendDeclarationId,
            DividendRecipientClassification recipientClassification, Guid? recipientCompanyId,
            CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"dividend-declaration:{companyId:N}:{dividendDeclarationId:N}", token);
                var declaration = await _db.DividendDeclarations.FirstOrDefaultAsync(
                    d => d.Id == dividendDeclarationId && d.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Dividend declaration not found.");
                if (declaration.IsPaid)
                    throw new InvalidOperationException("A paid dividend recipient classification is immutable; use a controlled disclosure correction.");
                await ValidateRecipientAsync(companyId, recipientClassification, recipientCompanyId, token);
                var before = new { declaration.RecipientClassification, declaration.RecipientCompanyId };
                declaration.RecipientClassification = recipientClassification;
                declaration.RecipientCompanyId = recipientCompanyId;
                _audit.Record(companyId, _db.CurrentUserId, "Dividend recipient classified", "Equity",
                    nameof(DividendDeclaration), declaration.Id, before,
                    new { declaration.RecipientClassification, declaration.RecipientCompanyId });
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }

        private async Task ValidateRecipientAsync(Guid companyId, DividendRecipientClassification classification,
            Guid? recipientCompanyId, CancellationToken ct)
        {
            if (!Enum.IsDefined(classification))
                throw new ArgumentOutOfRangeException(nameof(classification), "Unknown dividend recipient classification.");
            if (classification == DividendRecipientClassification.IntraGroupCompany)
            {
                if (!recipientCompanyId.HasValue || recipientCompanyId.Value == companyId ||
                    !await _db.Companies.AnyAsync(c => c.Id == recipientCompanyId.Value, ct))
                    throw new InvalidOperationException("An intra-group dividend must identify a different company in the same tenant.");
            }
            else if (recipientCompanyId.HasValue)
                throw new InvalidOperationException("A recipient company is only valid for an intra-group dividend.");
        }

        /// <summary>Dr Dividends Payable, Cr Bank -- settles the declared dividend in cash.</summary>
        public Task<DividendDeclaration> PayAsync(Guid companyId, Guid dividendDeclarationId, DateTime paymentDate,
            Guid dividendsPayableAccountId, Guid bankAccountId, CancellationToken ct = default)
        {
            if (paymentDate == default)
                throw new InvalidOperationException("A valid dividend payment date is required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"dividend-declaration:{companyId:N}:{dividendDeclarationId:N}", token);
                var declaration = await _db.DividendDeclarations.FirstOrDefaultAsync(
                    d => d.Id == dividendDeclarationId && d.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Dividend declaration not found.");
                if (declaration.IsPaid) throw new InvalidOperationException("This dividend has already been paid.");

                var je = await _gl.PostAsync(companyId, paymentDate, JournalSource.Bank, "Dividend payment", null,
                    new[]
                    {
                        new GlLineRequest(dividendsPayableAccountId, declaration.Amount, 0m, declaration.Currency, 1m, null, "Dividends payable settled"),
                        new GlLineRequest(bankAccountId, 0m, declaration.Amount, declaration.Currency, 1m, null, "Cash paid to shareholders")
                    }, token);
                declaration.IsPaid = true;
                declaration.PaymentDate = paymentDate;
                declaration.PaymentJournalEntryId = je.Id;
                await _db.SaveChangesAsync(token);
                return declaration;
            }, ct);
        }
    }
}
