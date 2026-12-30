/**
 * Checkout form contract, transcribed from the server — not guessed.
 *
 * Sources:
 *   src/Ordering/Ordering.Application/Orders/Commands/OrderCommands.cs
 *     (CreateOrderCommand, AddressDto)
 *   src/Ordering/Ordering.Domain/Orders/OrderAddresses.cs
 *     (ShippingAddress.Create required fields)
 *
 * The API stamps CustomerId from the JWT subject and the IdempotencyFilter
 * overwrites IdempotencyKey from the X-Idempotency-Key header, so neither is
 * trusted from the form — but both are still SENT (a zero-GUID placeholder and
 * the header key respectively) so the body matches the command shape instead
 * of relying on serializer defaults.
 */

import { isGuid } from '@/lib/validation/guid';
import { isCountryCode } from '@/lib/orders/countries';
import { readPhone } from '@/lib/orders/phone';
import type { Messages } from '@/lib/i18n';

export interface CheckoutAddressInput {
  recipientName: string;
  street: string;
  city: string;
  state: string;
  postalCode: string;
  country: string;
  phone: string;
}

export interface CheckoutInput {
  customerName: string;
  customerEmail: string;
  shipping: CheckoutAddressInput;
  /** Omitted when billing matches shipping — the action copies it server-side. */
  billing?: CheckoutAddressInput;
  sameAsBilling: boolean;
  couponCode?: string;
}

export type CheckoutErrors = Partial<
  Record<'customerName' | 'customerEmail' | 'couponCode', string> &
    Record<`shipping.${keyof CheckoutAddressInput}` | `billing.${keyof CheckoutAddressInput}`, string>
>;

const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

// Re-exported so checkout callers keep one import: the key-shape guard is part
// of this module's contract (a tampered idempotency key must fall back to a
// fresh one), while the pattern itself lives in lib/validation/guid.ts.
export { isGuid };

function checkAddress(
  prefix: 'shipping' | 'billing',
  address: CheckoutAddressInput,
  errors: CheckoutErrors,
  text: Messages['checkout']['invalid'],
): void {
  // Required set mirrors ShippingAddress.Create, which throws on a blank
  // recipientName/street/city/country (an ArgumentException would otherwise
  // surface as a 500 instead of a field error).
  if (!address.recipientName.trim()) errors[`${prefix}.recipientName`] = text.recipient;
  if (!address.street.trim()) errors[`${prefix}.street`] = text.street;
  if (!address.city.trim()) errors[`${prefix}.city`] = text.city;
  if (!isCountryCode(address.country)) errors[`${prefix}.country`] = text.country;
  if (address.phone.trim() && !readPhone(address.phone)) errors[`${prefix}.phone`] = text.phone;
}

/**
 * Validate a checkout submission before any network call.
 *
 * Runs in the server action (authoritative) and shapes the client form's
 * required attributes — the two must agree, or the browser blocks what the
 * server allows and vice versa.
 */
export function validateCheckoutInput(input: CheckoutInput, t: Messages): CheckoutErrors {
  const text = t.checkout.invalid;
  const errors: CheckoutErrors = {};

  if (!input.customerName.trim()) {
    errors.customerName = text.name;
  }

  if (!EMAIL_PATTERN.test(input.customerEmail.trim())) {
    errors.customerEmail = text.email;
  }

  checkAddress('shipping', input.shipping, errors, text);

  if (!input.sameAsBilling && input.billing) {
    checkAddress('billing', input.billing, errors, text);
  }

  return errors;
}

export function hasCheckoutErrors(errors: CheckoutErrors): boolean {
  return Object.keys(errors).length > 0;
}

const field = (form: FormData, name: string): string => String(form.get(name) ?? '').trim();

function readAddress(form: FormData, prefix: 'shipping' | 'billing'): CheckoutAddressInput {
  return {
    recipientName: field(form, `${prefix}.recipientName`),
    street: field(form, `${prefix}.street`),
    city: field(form, `${prefix}.city`),
    state: field(form, `${prefix}.state`),
    postalCode: field(form, `${prefix}.postalCode`),
    country: field(form, `${prefix}.country`),
    phone: field(form, `${prefix}.phone`),
  };
}

/** Reads the form the same way in the browser and in the server action. */
export function readCheckoutForm(form: FormData): CheckoutInput {
  const sameAsBilling = form.get('sameAsBilling') === 'on';
  return {
    customerName: field(form, 'customerName'),
    customerEmail: field(form, 'customerEmail'),
    shipping: readAddress(form, 'shipping'),
    billing: sameAsBilling ? undefined : readAddress(form, 'billing'),
    sameAsBilling,
    couponCode: field(form, 'couponCode') || undefined,
  };
}
