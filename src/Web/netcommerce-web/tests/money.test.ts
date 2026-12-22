import { describe, expect, it } from 'vitest';

import { formatMoney } from '@/lib/format/money';

describe('formatMoney', () => {
  it('renders a USD amount with cents', () => {
    expect(formatMoney(1299, 'USD', 'en')).toBe('$1,299.00');
  });

  it('renders a fractional amount without losing precision', () => {
    expect(formatMoney(19.99, 'USD', 'en')).toBe('$19.99');
  });

  it('renders zero as a real zero, not a dash', () => {
    expect(formatMoney(0, 'USD', 'en')).toBe('$0.00');
  });

  it('uses no decimals for a zero-decimal currency', () => {
    expect(formatMoney(1500, 'JPY', 'en')).toContain('1,500');
    expect(formatMoney(1500, 'JPY', 'en')).not.toContain('.00');
  });

  it('handles a EUR amount', () => {
    expect(formatMoney(10, 'EUR', 'en')).toContain('10.00');
  });

  it('marks a MISSING currency rather than printing a bare number', () => {
    // A bare "1299.00" reads as a claim about a price with no unit; "??" makes
    // the missing data visible instead of implying a default.
    expect(formatMoney(1299, null, 'en')).toBe('1299.00 ??');
    expect(formatMoney(1299, undefined, 'en')).toBe('1299.00 ??');
  });

  it('falls back to amount + code for a malformed ISO currency', () => {
    // Intl throws RangeError on an invalid code; the catalog tile must survive.
    expect(() => formatMoney(5, 'NOT-A-CODE', 'en')).not.toThrow();
    expect(formatMoney(5, 'NOT-A-CODE', 'en')).toContain('5.00');
  });

  it.each([Number.NaN, Number.POSITIVE_INFINITY, Number.NEGATIVE_INFINITY])(
    'renders %p as an em dash rather than "NaN"',
    (amount) => {
      expect(formatMoney(amount, 'USD', 'en')).toBe('—');
    },
  );

  it('is case-insensitive about the currency code', () => {
    expect(formatMoney(5, 'usd', 'en')).toBe(formatMoney(5, 'USD', 'en'));
  });
});

describe('formatMoney in Georgian', () => {
  it.each([
    [1299, 'GEL', '1\u00A0299,00\u00A0₾'],
    [0, 'GEL', '0,00\u00A0₾'],
    [-19.99, 'EUR', '-19,99\u00A0€'],
    [1500, 'JPY', '1\u00A0500\u00A0JPY'],
  ])('writes %d %s the Georgian way', (amount, currency, expected) => {
    expect(formatMoney(amount, currency, 'ka')).toBe(expected);
  });

  it('falls back to amount + code for a malformed ISO currency', () => {
    expect(formatMoney(5, 'NOT-A-CODE', 'ka')).toBe('5.00 NOT-A-CODE');
  });
});
