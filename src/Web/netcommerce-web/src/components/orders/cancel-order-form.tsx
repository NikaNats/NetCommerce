'use client';

import { useActionState, useRef } from 'react';

import {
  cancelOrderAction,
  type CancelOrderState,
} from '@/app/orders/[id]/actions';
import { Button, button } from '@/components/ui/button';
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
  const details = useRef<HTMLDetailsElement>(null);
  const [state, action, pending] = useActionState(cancelOrderAction, INITIAL);

  return (
    <section className="border-t border-line-2 pt-8" aria-labelledby="cancel-heading">
      <h2 id="cancel-heading" className="text-h4">
        {t.order.cancelTitle}
      </h2>
      <p className="mt-2 max-w-[60ch] text-secondary text-fg-2">
        {inGracePeriod ? t.order.cancelFree : t.order.cancelRefund}
      </p>
      {/* It cannot be undone, so it takes a second step. Native, to work without JavaScript too. */}
      <details
        ref={details}
        className="group mt-5"
        onToggle={(event) => {
          if (event.currentTarget.open) event.currentTarget.querySelector<HTMLInputElement>('input[name=reason]')?.focus();
        }}
      >
        <summary className={button({ variant: 'destructive', className: 'group-open:hidden' })}>{t.order.cancel}</summary>
        <form action={action} className="grid max-w-md gap-4">
          <input type="hidden" name="orderId" value={orderId} />
          <p className="font-medium">{t.order.cancelFinal}</p>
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
          <div className="flex flex-wrap gap-3">
            <Button variant="destructive" type="submit" loading={pending}>
              {pending ? t.order.cancelling : t.order.cancel}
            </Button>
            <Button
              variant="ghost"
              disabled={pending}
              onClick={() => {
                if (!details.current) return;
                details.current.open = false;
                details.current.querySelector('summary')?.focus();
              }}
            >
              {t.order.keep}
            </Button>
          </div>
        </form>
      </details>
      <p className="notice mt-4 empty:hidden" data-tone={state.ok ? 'good' : 'alert'} role="status">
        {state.message}
      </p>
    </section>
  );
}
