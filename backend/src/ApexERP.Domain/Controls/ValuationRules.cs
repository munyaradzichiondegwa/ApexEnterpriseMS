namespace ApexERP.Domain.Controls
{
    public sealed record ObligationPrice(string Key, decimal StandaloneSellingPrice);

    /// <summary>IFRS 15 step 4, IAS 36, IAS 2 and credit/cash rules as pure, testable functions (spec 5, 6, 17, 19).</summary>
    public static class ValuationRules
    {
        /// <summary>Allocates a transaction price across obligations in proportion to standalone selling price. Rounding remainder goes to the largest obligation so the total is exact.</summary>
        public static IReadOnlyDictionary<string, decimal> AllocateTransactionPrice(decimal transactionPrice, IReadOnlyList<ObligationPrice> obligations, int scale = 2)
        {
            if (obligations.Count == 0) throw new InvalidOperationException("A contract needs at least one performance obligation.");
            var totalSsp = obligations.Sum(o => o.StandaloneSellingPrice);
            if (totalSsp <= 0) throw new InvalidOperationException("Standalone selling prices must be positive.");
            var result = new Dictionary<string, decimal>();
            foreach (var o in obligations)
                result[o.Key] = Math.Round(transactionPrice * o.StandaloneSellingPrice / totalSsp, scale, MidpointRounding.ToEven);
            var diff = transactionPrice - result.Values.Sum();
            if (diff != 0m) { var largest = obligations.OrderByDescending(o => o.StandaloneSellingPrice).First().Key; result[largest] += diff; }
            return result;
        }

        /// <summary>Recoverable amount is the higher of fair value less costs to sell and value in use; the loss is carrying less recoverable, never negative.</summary>
        public static (decimal Recoverable, decimal Loss) Impairment(decimal carrying, decimal fairValueLessCosts, decimal valueInUse)
        {
            var recoverable = Math.Max(fairValueLessCosts, valueInUse);
            return (recoverable, Math.Max(0m, carrying - recoverable));
        }

        /// <summary>Present value of annual cash flows at a discount rate (value in use). Flow 1 is one year away.</summary>
        public static decimal PresentValue(IReadOnlyList<decimal> annualCashFlows, decimal discountRatePct)
        {
            if (discountRatePct <= -100m) throw new ArgumentOutOfRangeException(nameof(discountRatePct));
            var r = 1m + discountRatePct / 100m; decimal pv = 0m, factor = 1m;
            foreach (var cf in annualCashFlows) { factor *= r; pv += cf / factor; }
            return Math.Round(pv, 2, MidpointRounding.ToEven);
        }

        /// <summary>Inventory is carried at the lower of cost and net realisable value (IAS 2). Returns per-unit NRV and total write-down.</summary>
        public static (decimal NrvPerUnit, decimal WriteDown) NrvWriteDown(decimal quantity, decimal unitCost, decimal estimatedSellingPrice, decimal costsToSell)
        {
            if (quantity < 0m || unitCost < 0m || estimatedSellingPrice < 0m || costsToSell < 0m)
                throw new ArgumentOutOfRangeException(nameof(quantity),
                    "Inventory quantity, cost, selling price and costs to sell cannot be negative.");
            // Inventory cannot be carried below zero. A negative net realisable value
            // therefore floors the recoverable amount at zero, not below the cost basis.
            var nrv = Math.Max(0m, estimatedSellingPrice - costsToSell);
            var writeDown = Math.Max(0m, (unitCost - nrv) * quantity);
            return (nrv, decimal.Round(writeDown, 6, MidpointRounding.AwayFromZero));
        }

        /// <summary>
        /// Selects the complete effective-dated IFRS 9 loss-rate matrix for a reporting date.
        /// Historical versions remain available for reproducible comparative and restated runs.
        /// </summary>
        public static IReadOnlyList<(int FromDays, int ToDays, decimal LossRatePct)> SelectEffectiveLossRateMatrix(
            IEnumerable<(DateTime EffectiveFrom, int FromDays, int ToDays, decimal LossRatePct)> versions,
            DateTime asOf)
        {
            var effective = versions.Where(x => x.EffectiveFrom.Date <= asOf.Date).ToList();
            if (effective.Count == 0)
                throw new InvalidOperationException("No loss-rate matrix is effective on the reporting date.");
            var latestEffectiveDate = effective.Max(x => x.EffectiveFrom);
            var selected = effective.Where(x => x.EffectiveFrom == latestEffectiveDate)
                .OrderBy(x => x.FromDays).ToList();
            if (selected.Count == 0 || selected[0].FromDays != 0 ||
                selected.Any(x => x.FromDays < 0 || x.ToDays < x.FromDays ||
                    x.LossRatePct < 0m || x.LossRatePct > 100m))
                throw new InvalidOperationException("The effective IFRS 9 loss-rate matrix is invalid.");
            for (var i = 1; i < selected.Count; i++)
                if (selected[i].FromDays != selected[i - 1].ToDays + 1)
                    throw new InvalidOperationException("The effective IFRS 9 loss-rate matrix contains gaps or overlaps.");
            return selected.Select(x => (x.FromDays, x.ToDays, x.LossRatePct)).ToList();
        }

        /// <summary>Credit exposure check (spec 17): open balance plus the new sale against the limit or an unexpired override.</summary>
        public static bool WithinCreditLimit(decimal limit, decimal? activeOverride, decimal openBalance, decimal newAmount) =>
            limit <= 0m /* 0 = no limit configured */ || openBalance + newAmount <= Math.Max(limit, activeOverride ?? 0m);

        /// <summary>Normalises a supplier invoice number so INV-001, inv 001 and "INV001" collide (spec 16 duplicate detection).</summary>
        public static string NormaliseInvoiceNo(string? no)
        {
            var compact = new string((no ?? string.Empty)
                .Where(char.IsLetterOrDigit)
                .Select(char.ToUpperInvariant)
                .ToArray());
            if (compact.Length == 0 || compact.All(character => character == '0'))
                return string.Empty;

            // Remove leading zeroes from each numeric segment, not just from the
            // beginning of the whole identifier: INV-0007 and INV7 are the same
            // supplier document, while A000B remains distinct from AB.
            var normalized = new System.Text.StringBuilder(compact.Length);
            for (var index = 0; index < compact.Length;)
            {
                if (!char.IsDigit(compact[index]))
                {
                    normalized.Append(compact[index]);
                    index++;
                    continue;
                }

                var end = index;
                while (end < compact.Length && char.IsDigit(compact[end]))
                    end++;

                var significantStart = index;
                while (significantStart < end && compact[significantStart] == '0')
                    significantStart++;

                if (significantStart < end)
                    normalized.Append(compact, significantStart, end - significantStart);
                else if (index > 0)
                    normalized.Append('0');

                index = end;
            }

            return normalized.ToString();
        }

        public static bool LikelyDuplicate(
            string? noA, decimal amountA, string? currencyA, DateTime dateA,
            string? noB, decimal amountB, string? currencyB, DateTime dateB)
        {
            var normalizedA = NormaliseInvoiceNo(noA);
            var sameNo = normalizedA.Length > 0 &&
                string.Equals(normalizedA, NormaliseInvoiceNo(noB), StringComparison.Ordinal);
            var sameCurrency = !string.IsNullOrWhiteSpace(currencyA) &&
                !string.IsNullOrWhiteSpace(currencyB) &&
                string.Equals(currencyA.Trim(), currencyB.Trim(), StringComparison.OrdinalIgnoreCase);
            // Raw transaction amounts are comparable only when their currencies agree.
            // Do not flag USD 100 and ZWG 100 as duplicates merely because their numerals match.
            var sameAmountAndDate = sameCurrency && amountA == amountB && dateA.Date == dateB.Date;
            return sameNo || sameAmountAndDate;
        }

        /// <summary>Withholding tax on the VAT-exclusive amount (spec 16 / 25.2). Rate is configuration.</summary>
        public static decimal Withholding(decimal vatExclusive, decimal ratePct) => Math.Round(vatExclusive * ratePct / 100m, 2, MidpointRounding.ToEven);

        /// <summary>13-week style forecast: receipts by due-date week from open receivables minus payments by due-date week from open payables.</summary>
        public static IReadOnlyList<(int Week, decimal Inflow, decimal Outflow, decimal Net, decimal Closing)> CashForecast(
            decimal openingCash, DateTime asOf, IEnumerable<(DateTime Due, decimal Amount)> receivables, IEnumerable<(DateTime Due, decimal Amount)> payables, int weeks = 13)
        {
            var rows = new List<(int, decimal, decimal, decimal, decimal)>();
            var rec = receivables.ToList(); var pay = payables.ToList(); var closing = openingCash;
            for (var w = 1; w <= weeks; w++)
            {
                var start = asOf.Date.AddDays((w - 1) * 7); var end = start.AddDays(7);
                // overdue items land in week 1
                bool InWeek(DateTime d) => (w == 1 && d.Date < end) || (d.Date >= start && d.Date < end);
                var inflow = rec.Where(r => InWeek(r.Due)).Sum(r => r.Amount);
                var outflow = pay.Where(p => InWeek(p.Due)).Sum(p => p.Amount);
                closing += inflow - outflow;
                rows.Add((w, inflow, outflow, inflow - outflow, closing));
            }
            return rows;
        }
    }
}
