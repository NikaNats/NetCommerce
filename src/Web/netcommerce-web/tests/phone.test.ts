import { expect, it } from 'vitest';

import { validateCheckoutInput } from '@/lib/orders/checkout';
import { formatPhone, readPhone } from '@/lib/orders/phone';
import { createI18n } from '@/lib/i18n';

it('reads a Georgian number however it is typed', () => {
  for (const typed of ['555123456', '555 12 34 56', '(555) 12-34-56', '0555123456', '995555123456', '+995 555 12 34 56', '00995555123456']) {
    expect(readPhone(typed)).toBe('+995555123456');
  }
  expect(formatPhone('555-123456')).toBe('+995 555 12 34 56');
});

it('keeps a foreign number and refuses what is not one', () => {
  expect(readPhone('+44 20 7946 0958')).toBe('+442079460958');
  expect(['12', 'phone', '+0123456789', '5551234567'].map(readPhone)).toEqual([null, null, null, null]);
  expect(formatPhone('12')).toBe('12');
});

it('is optional at checkout, but must be a number when given', () => {
  const { t } = createI18n('en');
  const shipping = { recipientName: 'A', street: 'S', city: 'C', state: '', postalCode: '', country: 'GE', phone: '' };
  const errors = (phone: string) =>
    validateCheckoutInput(
      { customerName: 'A', customerEmail: 'a@b.ge', shipping: { ...shipping, phone }, sameAsBilling: true },
      t,
    );
  expect(errors('')).toEqual({});
  expect(errors('12')).toEqual({ 'shipping.phone': t.checkout.invalid.phone });
});
