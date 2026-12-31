import type { Locale } from '@/lib/i18n/locale';

/**
 * Money formatting for display only.
 *
 * ## Never use this for arithmetic
 *
 * The server sends `decimal` and computes `Basket.totalPrice` itself. Formatting
 * here must never feed a value back into a request: `Number(x)` on a formatted
 * string is how a "1299.00" becomes 1299 and a summed total drifts from
 * checkout by cents. Format at the edge, keep numbers as numbers.
 */

// Fraction digits come from Intl's per-currency defaults (JPY/KRW/HUF: 0,
// BHD/KWD: 3, GEL/USD/EUR: 2 …). The previous hand-rolled set forced 0 or 2
// digits for everything, misrendering HUF/BHD-class currencies.

const SYMBOLS: Record<string, string> = { GEL: '₾', USD: '$', EUR: '€', GBP: '£' };

const NO_BREAK_SPACE = '\u00A0';

/**
 * Georgian notation: "1 234,50 ₾". Built from the English parts because browsers may
 * ship without Georgian locale data, and then the server and the browser would disagree.
 */
function georgianAmount(amount: number, code: string, options: Intl.NumberFormatOptions): string {
  const number = new Intl.NumberFormat('en-US', { ...options, style: 'currency', currency: code })
    .formatToParts(amount)
    .map(({ type, value }) => {
      if (type === 'group') return NO_BREAK_SPACE;
      if (type === 'decimal') return ',';
      return type === 'integer' || type === 'fraction' || type === 'minusSign' ? value : '';
    })
    .join('');
  return `${number}${NO_BREAK_SPACE}${SYMBOLS[code] ?? code}`;
}

/**
 * Format an amount with its currency.
 *
 * Falls back to a plain 2-decimal rendering for an unknown or missing currency
 * rather than throwing: a malformed price must not blank the whole catalog tile.
 * A missing currency is shown as an explicit marker rather than a bare number,
 * because "1299.00" with no currency reads as a claim about a price.
 */
export function formatMoney(
  amount: number,
  currency: string | null | undefined,
  locale: Locale,
  /** Leaves out ".00". For prices to look at, not for bills, where the columns must line up. */
  short = false,
): string {
  const options: Intl.NumberFormatOptions =
    short && Number.isInteger(amount) ? { minimumFractionDigits: 0, maximumFractionDigits: 0 } : {};
  if (!Number.isFinite(amount)) {
    return '—';
  }

  if (!currency) {
    return `${amount.toFixed(2)} ??`;
  }

  const code = currency.toUpperCase();

  try {
    if (locale === 'ka') return georgianAmount(amount, code, options);

    return new Intl.NumberFormat('en-US', {
      ...options,
      style: 'currency',
      currency: code,
    }).format(amount);
  } catch {
    // Intl throws RangeError on a malformed ISO code.
    return `${amount.toFixed(2)} ${code}`;
  }
}
