namespace ApexERP.Application.Services;

/// <summary>
/// Functional-currency allocation for a monetary item. The caller must supply the
/// invoice's evidenced remaining carrying amount (including allocated revaluations),
/// not its original exchange rate or the control account's aggregate balance.
/// Positive gain is a credit to FX income; negative gain is a debit to FX expense.
/// </summary>
public static class RealisedFxSettlement
{
    public sealed record Result(decimal CarryingReleased, decimal CashBase, decimal Gain);

    public static Result Calculate(decimal outstandingForeign, decimal carryingBase,
        decimal appliedForeign, decimal settlementRate, bool receivable)
    {
        if (outstandingForeign <= 0 || carryingBase < 0 || appliedForeign <= 0 ||
            appliedForeign > outstandingForeign || settlementRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(appliedForeign),
                "A positive allocation within the outstanding balance and a positive settlement rate are required.");
        if (JournalValidator.Round(outstandingForeign) != outstandingForeign ||
            JournalValidator.Round(appliedForeign) != appliedForeign ||
            JournalValidator.Round(carryingBase) != carryingBase)
            throw new ArgumentException("Settlement amounts must use the ledger's six-decimal precision.");

        // Release the exact residual on final settlement to avoid stranded rounding.
        var released = appliedForeign == outstandingForeign ? carryingBase :
            JournalValidator.Round(carryingBase * appliedForeign / outstandingForeign);
        var cash = JournalValidator.Round(appliedForeign * settlementRate);
        var gain = receivable ? cash - released : released - cash;
        return new Result(released, cash, gain);
    }
}
