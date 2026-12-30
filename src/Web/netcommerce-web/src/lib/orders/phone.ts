/**
 * A phone number as the courier dials it, or null when the text is not one. A Georgian number
 * may be typed without the country code, with spaces, dashes or brackets: 555 12 34 56.
 */
export function readPhone(text: string): string | null {
  const digits = text.replace(/[\s().-]/g, '').replace(/^00/, '+');
  if (/^[1-9]\d{8}$/.test(digits)) return `+995${digits}`;
  if (/^0[1-9]\d{8}$/.test(digits)) return `+995${digits.slice(1)}`;
  if (/^995\d{9}$/.test(digits)) return `+${digits}`;
  return /^\+[1-9]\d{7,14}$/.test(digits) ? digits : null;
}

/** Groups the digits of a Georgian number, so that a mistake is easy to see. */
export function formatPhone(text: string): string {
  const georgian = /^\+995(\d{3})(\d{2})(\d{2})(\d{2})$/.exec(readPhone(text) ?? '');
  return georgian ? `+995 ${georgian.slice(1).join(' ')}` : text;
}
