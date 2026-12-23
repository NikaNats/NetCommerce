import { apiFetch } from '@/lib/api/client.server';
import type { PaginatedResponse } from '@/lib/catalog/products';

/**
 * Server-side order reads and writes.
 *
 * Everything here runs on the server and goes through `apiFetch`, so the bearer
 * token stays in the server session — same rule as catalog.server.ts.
 *
 * Sources:
 *   src/Api/Endpoints/Ordering/OrderEndpoints.cs
 *     (POST /api/v1/orders + IdempotencyFilter, DELETE /api/v1/orders/{id})
 *   src/Api/Endpoints/Common/IdempotencyFilter.cs
 *     (X-Idempotency-Key must be a GUID; the filter injects it into the command)
 *   src/Ordering/Ordering.Infrastructure/Handlers/CreateOrderHandler.cs
 *     (server-side pricing: ExpectedPrice is a guard, never a charge figure)
 */

export interface OrderLine {
  productId: string;
  title: string;
  quantity: number;
  unitPrice: number;
  /** Units refunded or on their way to be. */
  refundedQuantity?: number;
}

/** GET /api/v1/orders/{id}. `status` is the persisted enum: read it with mapOrderStatus. */
export interface OrderDetails {
  id: string;
  orderNumber: string;
  status: number;
  createdAt: string;
  paidAt?: string | null;
  shippedAt?: string | null;
  deliveredAt?: string | null;
  cancelledAt?: string | null;
  refundedAt?: string | null;
  cancellationReason?: string | null;
  totalAmount: number;
  shippingAmount: number;
  currency?: string | null;
  items?: OrderLine[] | null;
  carrier?: string | null;
  trackingNumber?: string | null;
  /** Money already returned for some items or the delivery. */
  partlyRefundedAmount?: number;
  /** The VAT inside totalAmount; zero for orders placed before the shop became a VAT payer. */
  taxAmount?: number;
}

/** One row of an order list, for the customer and for shop staff. */
export interface OrderSummary {
  id: string;
  orderNumber: string;
  status: number;
  createdAt: string;
  totalAmount: number;
  currency: string;
  itemCount: number;
  customerName?: string | null;
  refundedAt?: string | null;
}

/** The API answers 403/404 for an order that is missing or belongs to someone else. */
export function getOrder(orderId: string): Promise<OrderDetails> {
  return apiFetch<OrderDetails>(`/api/v1/orders/${encodeURIComponent(orderId)}`, { cache: 'no-store' });
}

/** GET /api/v1/orders: the signed-in customer's own orders, newest first. */
export function getMyOrders(page: number): Promise<PaginatedResponse<OrderSummary>> {
  return apiFetch<PaginatedResponse<OrderSummary>>(`/api/v1/orders?page=${page}`, { cache: 'no-store' });
}

export interface OrderItemInput {
  productId: string;
  quantity: number;
  /**
   * The unit price the basket showed, echoed back so the server can reject a
   * checkout when the catalog price moved underneath it (409 Conflict).
   * Never a charge figure — pricing is resolved server-side from the catalog.
   */
  expectedPrice?: number;
}

export interface OrderAddressInput {
  street: string;
  city: string;
  state: string;
  postalCode: string;
  country: string;
  recipientName: string;
  phoneNumber: string;
}

export interface CreateOrderInput {
  customerEmail: string;
  customerName: string;
  items: OrderItemInput[];
  shippingAddress: OrderAddressInput;
  billingAddress: OrderAddressInput;
  paymentMethod: string;
  couponCode?: string;
  /** The total the customer saw. The API answers 409 when the real total differs. */
  expectedTotal: number;
  /** The language of the order emails: "ka" or "en". */
  language: string;
}

/** Full price of an order that is not placed yet. */
export interface OrderQuote {
  shippingAmount: number;
  /** The VAT inside totalAmount, not on top of it. */
  taxAmount: number;
  discountAmount: number;
  totalAmount: number;
  currency: string;
}

/** POST /api/v1/orders/quote: stores nothing. */
export function quoteOrder(
  items: OrderItemInput[],
  country: string,
  couponCode?: string,
): Promise<OrderQuote> {
  return apiFetch<OrderQuote>('/api/v1/orders/quote', {
    method: 'POST',
    body: { items, country, couponCode },
    cache: 'no-store',
  });
}

/** POST /api/v1/orders — CustomerOnly + PerUser rate limit. Returns the order id. */
export async function createOrder(
  input: CreateOrderInput,
  idempotencyKey?: string,
): Promise<{ id: string }> {
  return apiFetch<{ id: string }>('/api/v1/orders', {
    method: 'POST',
    body: {
      // Placeholder: the endpoint overwrites CustomerId from the JWT subject
      // (accepting a client-supplied id would let customers order as each other).
      // Sent explicitly rather than omitted so the body matches the command shape.
      customerId: '00000000-0000-0000-0000-000000000000',
      customerEmail: input.customerEmail,
      customerName: input.customerName,
      items: input.items.map((item) => ({
        productId: item.productId,
        quantity: item.quantity,
        ...(item.expectedPrice === undefined
          ? {}
          : { expectedPrice: item.expectedPrice }),
      })),
      shippingAddress: input.shippingAddress,
      billingAddress: input.billingAddress,
      paymentMethod: input.paymentMethod,
      expectedTotal: input.expectedTotal,
      language: input.language,
      // The IdempotencyFilter overwrites this from the X-Idempotency-Key header
      // (which apiFetch always sends on mutations, minting one when the caller
      // did not supply it), so the body value is never authoritative — it only
      // satisfies the record shape. Echo the caller key when known.
      idempotencyKey: idempotencyKey ?? '00000000-0000-0000-0000-000000000000',
      ...(input.couponCode ? { couponCode: input.couponCode } : {}),
    },
    cache: 'no-store',
    idempotencyKey,
  });
}

export interface CancelOrderResult {
  id: string;
  message: string;
}

/** DELETE /api/v1/orders/{id} — CustomerOnly; only the owning customer may cancel. */
export async function cancelOrder(
  orderId: string,
  reason?: string,
  idempotencyKey?: string,
): Promise<CancelOrderResult> {
  const query = reason ? `?reason=${encodeURIComponent(reason)}` : '';
  return apiFetch<CancelOrderResult>(
    `/api/v1/orders/${encodeURIComponent(orderId)}${query}`,
    { method: 'DELETE', cache: 'no-store', idempotencyKey },
  );
}

/**
 * POST /api/v1/payments/setup-intents — CustomerOnly.
 *
 * Creates a Stripe SetupIntent for the signed-in customer. The browser confirms
 * it with Stripe.js (`confirmCardSetup`), which runs the bank's 3-D Secure check
 * while the customer is present, and the resulting payment method is saved for
 * the off-session charge the order saga makes after the grace period. Without
 * this, every card that needs 3-D Secure failed when the saga charged it.
 */
export async function createCardSetup(): Promise<{ setupIntentId: string; clientSecret: string }> {
  return apiFetch<{ setupIntentId: string; clientSecret: string }>('/api/v1/payments/setup-intents', {
    method: 'POST',
    body: {},
    cache: 'no-store',
  });
}
