import type { Locale } from '@/lib/i18n/locale';

// Written out because browsers may ship without Georgian locale data. A date that the
// server and the browser format differently breaks hydration.
const GEORGIAN_MONTHS = [
  'იანვარი',
  'თებერვალი',
  'მარტი',
  'აპრილი',
  'მაისი',
  'ივნისი',
  'ივლისი',
  'აგვისტო',
  'სექტემბერი',
  'ოქტომბერი',
  'ნოემბერი',
  'დეკემბერი',
] as const;

/**
 * Format a persisted instant.
 *
 * Rendered in a pinned UTC timezone so every viewer — and every render of the
 * same value — agrees. A client-timezone format would make two users disagree
 * about when an order shipped, and a hydration mismatch is worse than a slightly
 * odd format. The machine-readable value stays in the `dateTime` attribute for
 * anything that needs the exact instant.
 */
export function formatInstant(iso: string, locale: Locale): string {
  const parsed = new Date(iso);
  if (Number.isNaN(parsed.getTime())) return iso;

  if (locale === 'ka') {
    return `${parsed.getUTCDate()} ${GEORGIAN_MONTHS[parsed.getUTCMonth()]}, ${parsed.getUTCFullYear()}`;
  }

  return parsed.toLocaleDateString('en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  });
}
