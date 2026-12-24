using System;
using System.Collections.Generic;
using ApexERP.Domain.Common;

namespace ApexERP.Domain.Entities
{
    public enum ApSupplierCreditNoteStatus
    {
        Draft,
        Posted,
        Reversed
    }

    /// <summary>
    /// A supplier credit note is the AP subledger and GL consequence of a posted, invoiced
    /// supplier return. One return may create separate notes for separate source invoices.
    /// Source journals and source tax components are never edited.
    /// </summary>
    public class ApSupplierCreditNote : TenantEntity
    {
        public string CreditNoteNo { get; set; } = string.Empty;
        public Guid SupplierId { get; set; }
        public Guid SupplierReturnId { get; set; }
        public Guid ApInvoiceId { get; set; }
        public DateTime CreditNoteDate { get; set; }
        public string Currency { get; set; } = "USD";
        public decimal ExchangeRate { get; set; } = 1m;
        public decimal Subtotal { get; set; }
        public decimal VatAmount { get; set; }
        public decimal WhtAmount { get; set; }
        public decimal Total { get; set; }
        /// <summary>Net amount owed back by the supplier after WHT; this is the AP control debit.</summary>
        public decimal SupplierCreditAmount { get; set; }
        /// <summary>Unapplied portion of SupplierCreditAmount. Decreased only by controlled applications.</summary>
        public decimal CreditBalance { get; set; }
        public Guid ApControlAccountId { get; set; }
        public Guid? WhtPayableAccountId { get; set; }
        public Guid? SourceWhtTaxComponentId { get; set; }
        public Guid? FundCentreId { get; set; }
        public Guid? GrantId { get; set; }
        public Guid? ProjectId { get; set; }
        public Guid? JournalEntryId { get; set; }
        public Guid? ReversalJournalEntryId { get; set; }
        public DateTime? ReversedAtUtc { get; set; }
        public Guid? ReversedBy { get; set; }
        public string? ReversalReason { get; set; }
        public ApSupplierCreditNoteStatus Status { get; set; } = ApSupplierCreditNoteStatus.Draft;
        public ICollection<ApSupplierCreditNoteLine> Lines { get; set; } = new List<ApSupplierCreditNoteLine>();
    }

    /// <summary>Immutable source attribution and tax allocation for one returned AP invoice line.</summary>
    public class ApSupplierCreditNoteLine : TenantEntity
    {
        public Guid ApSupplierCreditNoteId { get; set; }
        public Guid SupplierReturnLineId { get; set; }
        public Guid ApInvoiceLineId { get; set; }
        public Guid? SourceVatTaxComponentId { get; set; }
        public decimal Quantity { get; set; }
        public decimal Subtotal { get; set; }
        public decimal VatAmount { get; set; }
        public decimal WhtAmount { get; set; }
        public decimal GrniAmount { get; set; }
        public decimal PriceVarianceAmount { get; set; }
        public Guid ExpenseOrAssetAccountId { get; set; }
        public Guid? GrniAccountId { get; set; }
        public Guid? PriceVarianceAccountId { get; set; }
        public Guid? VatInputAccountId { get; set; }
        public Guid? TaxCodeId { get; set; }
        public Guid? CostCentreId { get; set; }
    }

    /// <summary>
    /// Applies an already-posted supplier credit to a posted invoice. This is a subledger
    /// offset, not a second GL posting: the credit-note journal already reduced AP control.
    /// Reversal restores both balances and preserves the original application evidence.
    /// </summary>
    public class ApSupplierCreditApplication : TenantEntity
    {
        public Guid ApSupplierCreditNoteId { get; set; }
        public Guid ApInvoiceId { get; set; }
        public decimal AppliedAmount { get; set; }
        public DateTime ApplicationDate { get; set; }
        public DateTime? ReversedAtUtc { get; set; }
        public Guid? ReversedBy { get; set; }
        public string? ReversalReason { get; set; }
    }
}
