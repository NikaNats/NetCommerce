/**
 * Format a persisted instant.
 *
 * Rendered with a pinned UTC locale and timezone so every viewer — and every
 * render of the same value — agrees. A client-timezone format would make two
 * users disagree about when an order shipped, and a hydration mismatch is
 * worse than a slightly odd format. The machine-readable value stays in the
 * `dateTime` attribute for anything that needs the exact instant.
 */
export function formatInstant(iso: string): string {
  const parsed = new Date(iso);
  if (Number.isNaN(parsed.getTime())) return iso;

  return parsed.toLocaleDateString('en-GB', {
    day: 'numeric',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC',
  });
}
