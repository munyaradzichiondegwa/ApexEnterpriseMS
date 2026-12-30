// Display helpers shared by the finance screens. Pure functions so they can be tested.

function isKnownCurrencyCode(code: string): boolean {
  if (!/^[A-Z]{3}$/.test(code)) return false;
  const intl = Intl as typeof Intl & { supportedValuesOf?: (key: "currency") => string[] };
  const supported = intl.supportedValuesOf?.("currency");
  // ZWG is the current Zimbabwe Gold code and may be absent from older ICU data.
  if (code === "ZWG" || code === "ZWL") return true;
  if (supported) return supported.includes(code);
  return new Set([
    "USD", "ZAR", "GBP", "EUR", "BWP", "NAD", "AUD", "CAD", "JPY", "CNY",
    "INR", "KES", "TZS", "ZMW", "UGX", "AED", "CHF", "NZD", "SGD", "MUR",
  ]).has(code);
}

export function fmtMoney(value: number | null | undefined, currency?: string): string {
  if (value === null || value === undefined || Number.isNaN(value)) return "-";
  const code = typeof currency === "string" ? currency.trim().toUpperCase() : "";
  const number = new Intl.NumberFormat("en-US", {
    minimumFractionDigits: 2, maximumFractionDigits: 2,
  });
  // Never silently label an amount USD when the active legal entity currency is unknown
  // or invalid. Callers pass the transaction currency or the selected company's currency.
  if (!isKnownCurrencyCode(code)) return number.format(value);
  try {
    return new Intl.NumberFormat("en-US", {
      style: "currency", currency: code, minimumFractionDigits: 2, maximumFractionDigits: 2,
    }).format(value);
  } catch {
    return number.format(value);
  }
}

export function fmtNumber(value: number | null | undefined, digits = 2): string {
  if (value === null || value === undefined || Number.isNaN(value)) return "-";
  return value.toLocaleString("en-US", { minimumFractionDigits: digits, maximumFractionDigits: digits });
}

export function fmtDate(value: string | null | undefined): string {
  if (!value) return "-";
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? "-" : d.toISOString().slice(0, 10);
}

export function fmtDateTime(value: string | null | undefined): string {
  if (!value) return "-";
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? "-" : d.toISOString().slice(0, 16).replace("T", " ") + " UTC";
}

/** Today as yyyy-MM-dd for <input type="date">. */
export function today(): string {
  return new Date().toISOString().slice(0, 10);
}

/** Splits "AR,Manual" style lists and trims them. */
export function splitCsv(text: string): string[] {
  return text.split(",").map((s) => s.trim()).filter(Boolean);
}

/** "NrvWriteDown" -> "Nrv Write Down"; "DETECTED" stays readable. */
export function humanise(text: string | null | undefined): string {
  if (!text) return "";
  return text.replace(/_/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2");
}

export const STATUS_TONE: Record<string, "good" | "warn" | "bad" | "info" | "neutral"> = {
  Draft: "neutral", Approved: "info", Posted: "good", Active: "good", Completed: "good", Matched: "good", Reversed: "neutral",
  Pending: "warn", Failed: "bad", DeadLetter: "bad", Rejected: "bad", Cancelled: "neutral", Processed: "good",
  Reconciled: "good", Explained: "info", SignedOff: "good", Unreconciled: "bad", Certified: "good", Done: "good", Blocked: "bad", Waived: "info", Open: "warn",
  Critical: "bad", High: "bad", Medium: "warn", Low: "neutral", Released: "good", Authorised: "info", Verified: "good",
  DETECTED: "warn", CLASSIFIED: "warn", ASSIGNED: "info", INVESTIGATED: "info", RESOLVED: "info", INDEPENDENTLY_REVIEWED: "info", CLOSED: "good",
};
