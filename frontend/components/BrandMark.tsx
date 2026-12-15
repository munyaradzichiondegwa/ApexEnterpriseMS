import React from "react";

type BrandMarkProps = {
  compact?: boolean;
  inverse?: boolean;
  className?: string;
};

/** Shared ApexERP identity: the exact symbol used by the browser favicon. */
export default function BrandMark({ compact = false, inverse = true, className = "" }: BrandMarkProps) {
  const wordColor = inverse ? "text-white" : "text-[#19385d]";
  return (
    <div className={`inline-flex items-center gap-2.5 ${className}`} aria-label="ApexERP">
      <svg
        viewBox="0 0 64 64"
        role="img"
        aria-hidden="true"
        className={compact ? "h-8 w-8 shrink-0" : "h-12 w-12 shrink-0"}
      >
        <rect width="64" height="64" rx="12" fill="#fff" />
        <path d="M8 54 35.4 5.1c1.2-2.1 4.2-2.1 5.4.1l8.1 15.2-7.8 7.4-4.1-8.1L23.2 44.2 8 54Z" fill="#12385b" />
        <path d="m35.4 5.1 5.4-1.4 12.1 22.9-8.1 7.1-7.8-14.1-13.8 24.6L8 54 35.4 5.1Z" fill="#1599c9" />
        <path d="m43.3 32.7 8.5-7.4L63 54H49.8L39.2 34.9l4.1-2.2Z" fill="#ef8b2c" />
        <path d="M8 54 23.2 44.2l20.1-9.4c7.5-3.5 12.9-8.1 17.5-15.1-3.2 9.5-9.4 16.1-18.9 21.2L8 54Z" fill="#102f50" />
      </svg>
      <span className="min-w-0">
        <span className={`block font-extrabold tracking-tight leading-none ${wordColor} ${compact ? "text-base" : "text-2xl"}`}>ApexERP</span>
        {!compact && (
          <span className="mt-1 block text-[9px] font-semibold tracking-[.16em] text-[#ef8b2c]">
            INTEGRATE. OPTIMIZE. SCALE.
          </span>
        )}
      </span>
    </div>
  );
}
