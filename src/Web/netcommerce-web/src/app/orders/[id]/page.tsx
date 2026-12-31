import type { Metadata } from 'next';

import { ForgetDraft } from '@/app/checkout/forget-draft';
import { ParcelDrawing } from '@/components/illustrations';
import OrderTracker from '@/components/orders/order-tracker';
import { CancelOrderForm } from '@/components/orders/cancel-order-form';
import { OrderReceipt } from '@/components/orders/order-receipt';
import { ApiError } from '@/lib/api/client.server';
import { requireSession } from '@/lib/auth/guards';
import { firstParam, type SearchParams } from '@/lib/navigation/search-params';
import { getOrder } from '@/lib/orders/orders.server';
import { isCancellable, isInGracePeriod, mapOrderStatus } from '@/lib/orders/order-status';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.order.title, description: t.meta.order, robots: { index: false } };
}

/**
 * Order detail and live progress.
 *
 * ## Why the page is split in two
 *
 * The SERVER component renders the authoritative state it can already see — the
 * order number, the persisted status, the timeline — and hands it to a small client
 * component that owns the socket. That split is the whole point:
 *
 *   - the first paint is correct WITHOUT waiting for a websocket, because it comes
 *     from the persisted order rather than the stream;
 *   - the token never reaches the browser, because only the client component
 *     talks to the hub, and it authenticates with the session cookie;
 *   - the order payload is not shipped as a client bundle beyond what the tracker
 *     actually needs.
 *
 * ## Why reconciliation still exists
 *
 * The socket is an accelerator, not the source of truth. It can miss transitions
 * during a reconnect and may never deliver at all. The tracker therefore re-reads
 * this same order over the BFF route on connect, on reconnect, and on an interval.
 */
export default async function OrderPage({
  params,
  searchParams,
}: {
  params: Promise<{ id: string }>;
  searchParams: Promise<SearchParams>;
}) {
  const { id } = await params;
  const query = await searchParams;
  const warning = firstParam(query.warning);
  // Set by the checkout. A reload keeps it, which is harmless: it only changes the heading.
  const justPlaced = firstParam(query.placed) !== undefined;

  // Sign-in is required BEFORE the fetch, not after: this route must never render
  // another customer's order, and requireSession redirects rather than throwing, so
  // it is the correct tool here where the user is navigating to a page.
  await requireSession(`/orders/${id}`);
  const { t } = await getI18n();

  try {
    const order = await getOrder(id);

    // mapOrderStatus, NOT mapRealtimeStatus: this is the PERSISTED enum, and the
    // realtime mapper only knows the saga's free-form push strings. Passing one to
    // the other yields "Unknown(...)" and a false "status unavailable" banner.
    const statusName = mapOrderStatus(order.status);

    return (
      <main id="main" className="container-page container-text page stack gap-8!">
        <ForgetDraft />
        <header>
          {justPlaced ? (
            <div className="mb-6 w-44">
              <ParcelDrawing />
            </div>
          ) : null}
          <p className="text-secondary text-fg-3">{t.order.number(order.orderNumber)}</p>
          {justPlaced ? (
            <>
              <h1 className="mt-1">{t.order.thanks}</h1>
              <p className="mt-3 text-fg-2">{t.order.thanksBody}</p>
            </>
          ) : (
            <h1 className="mt-1">{t.order.title}</h1>
          )}
        </header>

        {warning === 'basket-not-cleared' ? (
          <p className="notice" data-tone="warning" role="status">
            {t.order.basketNotCleared}
          </p>
        ) : null}

        {warning === 'basket-changed' ? (
          <p className="notice" data-tone="warning" role="status">
            {t.order.basketChanged}
          </p>
        ) : null}

        {/* The key restarts it from the new status after the customer cancels here. */}
        <OrderTracker
          key={statusName}
          orderId={order.id}
          initialStatus={statusName}
          placedAt={order.createdAt}
          timeline={{
            paidAt: order.paidAt ?? null,
            shippedAt: order.shippedAt ?? null,
            deliveredAt: order.deliveredAt ?? null,
            cancelledAt: order.cancelledAt ?? null,
            refundedAt: order.refundedAt ?? null,
          }}
          cancellationReason={order.cancellationReason ?? null}
        />

        <OrderReceipt order={order} />

        {isCancellable(statusName) ? (
          <CancelOrderForm
            orderId={order.id}
            inGracePeriod={isInGracePeriod(statusName)}
          />
        ) : null}
      </main>
    );
  } catch (cause) {
    // Distinguish "not yours / not there" from "the API is down". Showing
    // "Something went wrong" for a 403 would send the user chasing a support ticket
    // for what is actually an ownership boundary.
    if (cause instanceof ApiError && (cause.status === 403 || cause.status === 404)) {
      return (
        <main id="main" className="container-page container-text page stack">
          <h1>{t.order.unavailable}</h1>
          <p className="notice" role="status">
            {t.order.unavailableBody}
          </p>
        </main>
      );
    }

    throw cause;
  }
}
