/** The mark and the name. The mark is the parcel from the drawings. */
export function Logo() {
  return (
    <span translate="no" className="flex items-center gap-2.5 text-[1.0625rem] font-semibold tracking-tight">
      <svg viewBox="0 0 32 32" className="size-7" aria-hidden="true">
        <path
          d="M4.5 8.5c7.6-1 15.4-1 23 0 .7 6 .6 12-.2 18-7.5 1-15 1-22.6 0-.8-6-.9-12-.2-18Z"
          fill="none"
          stroke="currentColor"
          strokeWidth="2.4"
          strokeLinejoin="round"
        />
        <path d="M12.5 8v11.5l3.5-2.6 3.5 2.6V8Z" fill="currentColor" />
      </svg>
      NetCommerce
    </span>
  );
}
