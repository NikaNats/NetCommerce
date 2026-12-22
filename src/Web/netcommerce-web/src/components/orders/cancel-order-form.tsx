'use client';

import { useActionState } from 'react';

import {
  cancelOrderAction,
  type CancelOrderState,
} from '@/app/orders/[id]/actions';
import { useI18n } from '@/lib/i18n/client';

const INITIAL: CancelOrderState = { ok: false, message: '' };

/**
 * Cancellation for a cancellable order.
 *
 * Rendered for every non-terminal persisted status — the server re-checks
 * ownership and state, so this gate is UX, not security. The copy depends on
 * the grace period (see isInGracePeriod): inside it cancellation is instant
 * and free because payment was never taken; past it the refund path runs, and
 * promising "free" would be false.
 *
 * A reason is optional; the API defaults it when blank.
 */
export function CancelOrderForm({
  orderId,
  inGracePeriod,
}: {
  orderId: string;
  inGracePeriod: boolean;
}) {
  const { t } = useI18n();
  const [state, action, pending] = useActionState(cancelOrderAction, INITIAL);

  return (
    <section className="panel stack" aria-label={t.order.cancelSection}>
      <h2 className="heading-minor" style={{ margin: 0 }}>
        {t.order.cancelTitle}
      </h2>
      <p style={{ margin: 0 }}>
        {inGracePeriod
          ? t.order.cancelFree
          : t.order.cancelRefund}
      </p>
      <form action={action} className="stack">
        <input type="hidden" name="orderId" value={orderId} />
        <div className="field">
          <label className="field-label" htmlFor={`cancel-reason-${orderId}`}>
            {t.order.cancelReason}
          </label>
          <input
            id={`cancel-reason-${orderId}`}
            name="reason"
            type="text"
            maxLength={200}
            placeholder={t.order.cancelReasonExample}
            disabled={pending}
          />
        </div>
        {state.message ? (
          <p className="notice" role="status" style={{ margin: 0 }}>
            {state.message}
          </p>
        ) : null}
        <div>
          <button className="btn btn--ghost" type="submit" disabled={pending}>
            {pending ? t.order.cancelling : t.order.cancel}
          </button>
        </div>
      </form>
    </section>
  );
}
