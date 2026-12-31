'use client';

import { AlertTriangle, Check, CircleCheck, CircleDashed } from 'lucide-react';
import { clsx } from 'clsx';

import { useOrderSaga } from '@/lib/real-time/use-order-saga';
import type { OrderStatusName } from '@/lib/orders/order-status';

import { describeStatus } from '@/lib/ui/status';
import { useI18n } from '@/lib/i18n/client';

/**
 * The live half of the order page.
 *
 * ## Why this is a Client Component
 *
 * It owns a websocket. `useOrderSaga` constructs a `HubConnection`, subscribes to
 * Wolverine's `ReceiveMessage`, and reconciles against REST on connect, on
 * reconnect, and on an interval. None of that can run during SSR.
 *
 * The boundary is drawn here on purpose: the server component above fetches the
 * authoritative order, so the FIRST PAINT is correct without the socket. This
 * component only improves on top of it. If the hub never connects, the page is
 * still accurate — just static.
 *
 * ## No token here
 *
 * The connection authenticates with `withCredentials`, i.e. the httpOnly session
 * cookie. A bearer token is never passed into client code.
 */
export interface OrderTimeline {
  paidAt: string | null;
  shippedAt: string | null;
  deliveredAt: string | null;
  cancelledAt: string | null;
  refundedAt: string | null;
}

export default function OrderTracker({
  orderId,
  initialStatus,
  placedAt,
  timeline,
  cancellationReason,
}: {
  orderId: string;
  /**
 * The server passes the persisted status name through unchanged. It is typed as the
 * `OrderStatusName` union rather than `string` so an unrecognised value cannot slip
 * in silently: `mapOrderStatus` returns `Unknown(<raw>)` for one, which
 * `describeStatus` renders as an explicit "refreshing" rather than a false success.
 */
initialStatus: OrderStatusName;
  placedAt: string;
  /**
   * Milestone timestamps from the OrderResponse projection, in domain order.
   * Each is null until the transition happens — a milestone renders only when
   * its instant exists, so the timeline can never claim an event that has not
   * occurred. The socket carries no timestamps, so this prop does not update
   * live; the 15s REST reconciliation re-reads it.
   */
  timeline: OrderTimeline;
  cancellationReason: string | null;
}) {
  const { t, date } = useI18n();
  const { status, connected, needsIntervention } = useOrderSaga(
    orderId,
    initialStatus,
  );

  const presentation = describeStatus(status, t);
  const Icon = TONE_ICONS[presentation.tone];
  // The push messages have names of their own, so the recorded times count as well.
  const reached = Math.max(
    1,
    STEPS_REACHED[status] ?? 0,
    timeline.deliveredAt ? 4 : timeline.shippedAt ? 3 : timeline.paidAt ? 2 : 1,
  );

  return (
    <section aria-labelledby="order-status-heading" className="grid gap-6">
      <h2 id="order-status-heading" className="sr-only">
        {t.order.progress}
      </h2>

      {status === 'Cancelled' || status === 'OnHold' ? null : (
        <Steps
          reached={reached}
          times={[placedAt, timeline.paidAt, timeline.shippedAt, timeline.deliveredAt]}
        />
      )}

      {/* `polite`, because an update must not interrupt what the shopper is reading. */}
      <p role="status" aria-live="polite" className="flex items-center gap-2.5 text-h4">
        <Icon
          size={22}
          strokeWidth={1.75}
          aria-hidden="true"
          className={TONE_COLORS[presentation.tone]}
        />
        {presentation.label}
      </p>

      {/* Without the socket the page still refreshes, only slower: nothing for a shopper to act on. */}
      {connected ? <p className="-mt-4 text-secondary text-fg-3">{t.order.live}</p> : null}

      {needsIntervention ? (
        <p className="notice" data-tone="warning" role="status">
          {t.order.review}
        </p>
      ) : null}

      {status === 'Cancelled' ? (
        <p className="notice" role="status">
          {cancellationReason ? `${t.order.cancelledBecause(cancellationReason)}. ` : ''}
          {t.order.cancelledNote}
        </p>
      ) : null}

      <dl className="grid gap-x-6 gap-y-4 text-sm empty:hidden sm:grid-cols-2 md:grid-cols-3">
        {[
          // The steps above give this date, and a cancelled order has no steps.
          { label: t.order.placed, value: status === 'Cancelled' || status === 'OnHold' ? date(placedAt) : null },
          { label: t.order.cancelledAt, value: timeline.cancelledAt ? date(timeline.cancelledAt) : null },
          { label: t.order.refundedAt, value: timeline.refundedAt ? date(timeline.refundedAt) : null },
        ]
          .filter(({ value }) => value !== null)
          .map(({ label, value }) => (
            <div key={label}>
              <dt className="text-fg-3">{label}</dt>
              <dd className="mt-0.5">{value}</dd>
            </div>
          ))}
      </dl>
    </section>
  );
}

const TONE_ICONS = { live: CircleDashed, good: CircleCheck, alert: AlertTriangle };
const TONE_COLORS = { live: 'text-blue', good: 'text-green', alert: 'text-red' };

/** How many of the four steps are behind the order. */
const STEPS_REACHED: Partial<Record<string, number>> = { Paid: 2, Shipped: 3, Delivered: 4 };

/** Received, paid, on its way, delivered. A time is shown only for a step that has happened. */
function Steps({ reached, times }: { reached: number; times: (string | null)[] }) {
  const { t, date } = useI18n();
  return (
    <ol className="grid gap-0 sm:grid-cols-4 sm:gap-3">
      {t.order.steps.map((name, at) => {
        const done = at < reached;
        const time = times[at];
        return (
          <li
            key={name}
            aria-current={at === reached - 1 ? 'step' : undefined}
            className="relative flex gap-3 pb-5 last:pb-0 sm:block sm:pb-0"
          >
            <span
              aria-hidden="true"
              className={clsx(
                'absolute top-6 bottom-0 left-[0.6875rem] w-0.5 sm:static sm:block sm:h-1 sm:w-full sm:rounded-full',
                done ? 'bg-fg' : 'bg-line-3',
                at === t.order.steps.length - 1 && 'max-sm:hidden',
              )}
            />
            <span
              aria-hidden="true"
              className={clsx(
                'flex size-6 shrink-0 items-center justify-center rounded-full sm:hidden',
                done ? 'bg-primary text-on-primary' : 'border-2 border-line-3',
              )}
            >
              {done ? <Check size={14} strokeWidth={2.5} /> : null}
            </span>
            <span className="sm:mt-3 sm:block">
              <span className={clsx('block text-sm', done ? 'font-medium' : 'text-fg-3')}>{name}</span>
              {done && time ? (
                <time dateTime={time} className="block text-caption text-fg-3">
                  {date(time)}
                </time>
              ) : null}
            </span>
          </li>
        );
      })}
    </ol>
  );
}
