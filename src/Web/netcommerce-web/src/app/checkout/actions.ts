'use server';

import { revalidatePath } from 'next/cache';
import { redirect } from 'next/navigation';
import type { Route } from 'next';

import { ApiError } from '@/lib/api/client.server';
import { actionErrorMessage, problemMessage } from '@/lib/api/action-error';
import { clearBasket, getBasket } from '@/lib/api/catalog.server';
import { newIdempotencyKey } from '@/lib/api/headers';
import { requireSession } from '@/lib/auth/guards';
import { canCheckout, type Basket } from '@/lib/basket/basket';
import {
  createCardSetup,
  createOrder,
  quoteOrder,
  type OrderItemInput,
  type OrderQuote,
} from '@/lib/orders/orders.server';
import {
  hasCheckoutErrors,
  isGuid,
  validateCheckoutInput,
  type CheckoutAddressInput,
  type CheckoutErrors,
} from '@/lib/orders/checkout';

export interface PlaceOrderState {
  ok: boolean;
  message: string;
  errors: CheckoutErrors;
}

const INITIAL_ERRORS: CheckoutErrors = {};

export type CardSetupResult = { ok: true; clientSecret: string } | { ok: false; message: string };

/**
 * Starts card verification: returns a SetupIntent client secret for
 * `stripe.confirmCardSetup` in the browser. Only the client secret (scoped to
 * this one SetupIntent) leaves the server; the Stripe secret key never does.
 */
export async function createCardSetupAction(): Promise<CardSetupResult> {
  await requireSession('/checkout');
  try {
    const setup = await createCardSetup();
    if (!setup.clientSecret) {
      return { ok: false, message: 'Card verification could not be started. Try again.' };
    }
    return { ok: true, clientSecret: setup.clientSecret };
  } catch (cause) {
    return {
      ok: false,
      message: actionErrorMessage(cause, {
        401: 'Your sign-in expired. Sign in again to place the order.',
      }),
    };
  }
}

export type QuoteResult = { ok: true; quote: OrderQuote } | { ok: false; message: string };

/** Prices the basket for a destination, so the shopper sees the full amount before ordering. */
export async function quoteOrderAction(country: string, couponCode: string): Promise<QuoteResult> {
  await requireSession('/checkout');
  try {
    const basket = await getBasket();
    return { ok: true, quote: await quoteOrder(orderItems(basket), country, couponCode || undefined) };
  } catch (cause) {
    return { ok: false, message: problemMessage(cause) };
  }
}

function orderItems(basket: Basket): OrderItemInput[] {
  return basket.items
    .filter((item) => item.quantity > 0)
    .map((item) => ({
      productId: item.productId,
      quantity: item.quantity,
      expectedPrice: item.price,
    }));
}

/** Stripe PaymentMethod ids: `pm_` followed by alphanumerics/underscores. */
const PAYMENT_METHOD_ID = /^pm_[A-Za-z0-9_]{1,250}$/;

function field(formData: FormData, name: string): string {
  return String(formData.get(name) ?? '').trim();
}

function readAddress(formData: FormData, prefix: string): CheckoutAddressInput {
  return {
    recipientName: field(formData, `${prefix}.recipientName`),
    street: field(formData, `${prefix}.street`),
    city: field(formData, `${prefix}.city`),
    state: field(formData, `${prefix}.state`),
    postalCode: field(formData, `${prefix}.postalCode`),
    country: field(formData, `${prefix}.country`),
    phone: field(formData, `${prefix}.phone`),
  };
}

/**
 * POST /api/v1/orders — the only route that turns a basket into an order.
 *
 * Items come from a server-side basket re-read, NEVER from the form: a
 * client-supplied product list would let the caller set their own contents
 * (and, without ExpectedPrice, silently accept a moved price). The form only
 * carries who/where, minted once per page load as the idempotency key so a
 * retry of the same logical order cannot create a second one.
 */
export async function placeOrderAction(
  _prev: PlaceOrderState,
  formData: FormData,
): Promise<PlaceOrderState> {
  await requireSession('/checkout');

  const sameAsBilling = formData.get('sameAsBilling') === 'on';
  const shipping = readAddress(formData, 'shipping');
  const billing = sameAsBilling ? { ...shipping } : readAddress(formData, 'billing');

  const errors = validateCheckoutInput({
    customerName: field(formData, 'customerName'),
    customerEmail: field(formData, 'customerEmail'),
    shipping,
    billing: sameAsBilling ? undefined : billing,
    sameAsBilling,
    couponCode: field(formData, 'couponCode') || undefined,
  });

  if (hasCheckoutErrors(errors)) {
    return { ok: false, message: 'Check the highlighted fields.', errors };
  }

  // Stripe payment method created in the browser by Stripe Elements. Only
  // the opaque pm_ id is posted; card data never reaches this server.
  const paymentMethodId = field(formData, 'paymentMethodId');
  if (!PAYMENT_METHOD_ID.test(paymentMethodId)) {
    return {
      ok: false,
      message: 'Enter your card details to place the order.',
      errors: INITIAL_ERRORS,
    };
  }

  const expectedTotal = Number(field(formData, 'expectedTotal'));
  if (!(expectedTotal > 0)) {
    return { ok: false, message: 'Wait for the total price, then place the order.', errors: INITIAL_ERRORS };
  }

  // The form's key identifies this logical order across retries. A tampered or
  // missing key falls back to a fresh one — which is safe (a new order) rather
  // than safe-looking but wrong (reusing another order's key).
  const rawKey = field(formData, 'idempotencyKey');
  const idempotencyKey = isGuid(rawKey) ? rawKey : newIdempotencyKey();

  let orderId: string;
  let orderedLines: { productId: string; quantity: number; price: number }[] = [];
  try {
    const basket = await getBasket();
    const lines = basket.items.filter((item) => item.quantity > 0);
    orderedLines = lines.map((item) => ({
      productId: item.productId,
      quantity: item.quantity,
      price: item.price,
    }));

    if (!canCheckout(basket)) {
      return { ok: false, message: 'Your basket is empty.', errors: INITIAL_ERRORS };
    }

    const created = await createOrder(
      {
        customerEmail: field(formData, 'customerEmail'),
        customerName: field(formData, 'customerName'),
        items: orderItems(basket),
        expectedTotal,
        shippingAddress: {
          street: shipping.street,
          city: shipping.city,
          state: shipping.state,
          postalCode: shipping.postalCode,
          country: shipping.country,
          recipientName: shipping.recipientName,
          phoneNumber: shipping.phone,
        },
        billingAddress: {
          street: billing.street,
          city: billing.city,
          state: billing.state,
          postalCode: billing.postalCode,
          country: billing.country,
          recipientName: billing.recipientName,
          phoneNumber: '',
        },
        // The fulfilment saga charges this payment method once the grace
        // period ends. Previously a 'card' constant was sent, which Stripe
        // cannot charge, so every production order failed payment.
        paymentMethod: paymentMethodId,
        couponCode: field(formData, 'couponCode') || undefined,
      },
      idempotencyKey,
    );
    orderId = created.id;
  } catch (cause) {
    if (cause instanceof ApiError && cause.status === 409) {
      // The server's price guard: the catalog moved under the basket. The
      // basket is UNCHANGED — send the user back to review it, not to retry
      // blindly into the same conflict. Surface the server's own detail
      // (which product, expected vs current price) when present, and name
      // the actual escape: updating a line's quantity reprices it, or
      // remove + re-add. The revalidate is behavior, so this branch stays
      // in the action; the wording of everything else is owned by
      // actionErrorMessage.
      revalidatePath('/basket');

      let detail = '';
      const body = cause.body as { detail?: unknown; title?: unknown } | undefined;
      if (body && typeof body.detail === 'string' && body.detail.length > 0) {
        detail = ` ${body.detail}`;
      }

      return {
        ok: false,
        message:
          `A price changed while you were checking out.${detail} Your basket is unchanged — ` +
          'reload this page to see the new total. If an item price changed, update its quantity ' +
          'in your basket first (this refreshes its price).',
        errors: INITIAL_ERRORS,
      };
    }

    return {
      ok: false,
      message: actionErrorMessage(cause, {
        401: 'Your sign-in expired. Sign in again to place the order.',
      }),
      errors: INITIAL_ERRORS,
    };
  }

  // The order exists; the basket is now stale. Clear ONLY if the basket
  // still matches exactly what was ordered — an item added between the
  // basket read and now (e.g. in another tab) must not be silently deleted
  // by the unconditional clear. Any mismatch or clear failure is surfaced
  // on the order page instead of being swallowed.
  const signature = (items: { productId: string; quantity: number; price: number }[]) =>
    items
      .map((i) => `${i.productId}:${i.quantity}:${i.price}`)
      .sort()
      .join('|');

  let warning: string | null = null;
  try {
    const current = await getBasket();
    const currentLines = current.items.filter((item) => item.quantity > 0);

    if (signature(currentLines) === signature(orderedLines)) {
      await clearBasket(newIdempotencyKey());
    } else {
      console.warn('[checkout] basket changed after order placement; leaving it intact', {
        orderId,
      });
      warning = 'basket-changed';
    }
  } catch (cause) {
    console.warn('[checkout] order placed but basket clear failed', cause);
    warning = 'basket-not-cleared';
  }

  revalidatePath('/basket');
  redirect(
    (warning ? `/orders/${orderId}?warning=${warning}` : `/orders/${orderId}`) as Route,
  );
}
