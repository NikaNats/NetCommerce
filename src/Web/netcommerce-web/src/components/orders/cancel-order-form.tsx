'use client';

import { useActionState } from 'react';

import {
  cancelOrderAction,
  type CancelOrderState,
} from '@/app/orders/[id]/actions';
import { Button } from '@/components/ui/button';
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
    <section className="border-t border-line-2 pt-8" aria-labelledby="cancel-heading">
      <h2 id="cancel-heading" className="text-h4">
        {t.order.cancelTitle}
      </h2>
      <p className="mt-2 max-w-[60ch] text-secondary text-fg-2">
        {inGracePeriod ? t.order.cancelFree : t.order.cancelRefund}
      </p>
      <form action={action} className="mt-5 grid max-w-md gap-4">
        <input type="hidden" name="orderId" value={orderId} />
        <label className="field">
          <span className="field-label">{t.order.cancelReason}</span>
          <input
            name="reason"
            type="text"
            maxLength={200}
            placeholder={t.order.cancelReasonExample}
            disabled={pending}
          />
        </label>
        <p className="notice empty:hidden" data-tone={state.ok ? 'good' : 'alert'} role="status">
          {state.message}
        </p>
        <Button variant="destructive" type="submit" loading={pending} className="justify-self-start">
          {pending ? t.order.cancelling : t.order.cancel}
        </Button>
      </form>
    </section>
  );
}
