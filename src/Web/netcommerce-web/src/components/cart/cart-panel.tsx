'use client';

import Link from 'next/link';

import { CartItem } from '@/components/cart/cart-item';
import { useCart } from '@/components/cart/cart-provider';
import { CartSummary } from '@/components/cart/cart-summary';
import { EmptyCartDrawing } from '@/components/illustrations';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { Sheet } from '@/components/ui/sheet';
import { useI18n } from '@/lib/i18n/client';

export function CartPanel() {
  const { t } = useI18n();
  const { cart, failed, drawerOpen, setDrawerOpen, removed } = useCart();
  const close = () => setDrawerOpen(false);

  const hasLines = cart !== null && cart.lines.length > 0;
  return (
    <Sheet
      open={drawerOpen}
      onOpenChange={setDrawerOpen}
      side="right"
      title={
        <>
          {t.basket.title}
          {hasLines ? <span className="ml-2 font-normal text-fg-3 tabular-nums">{cart.count}</span> : null}
        </>
      }
      footer={
        hasLines ? (
          <div className="grid gap-3">
            <CartSummary cart={cart} onNavigate={close} />
            <Link className={button({ variant: 'secondary', size: 'lg' })} href="/basket" onClick={close}>
              {t.basket.view}
            </Link>
          </div>
        ) : null
      }
    >
      <div role="status">
        {removed ? (
          <p className="notice mb-5 flex items-center justify-between gap-3">
            {removed.message}
            <button
              type="button"
              className="touch shrink-0 font-medium underline underline-offset-4"
              onClick={removed.undo}
            >
              {t.common.undo}
            </button>
          </p>
        ) : null}
      </div>
      {hasLines ? (
        <ul>
          {cart.lines.map((line) => (
            <CartItem key={line.productId} line={line} onNavigate={close} />
          ))}
        </ul>
      ) : failed ? (
        <p className="notice" role="alert">
          <strong>{t.basket.unavailable}</strong>
          {t.basket.unavailableBody}
        </p>
      ) : cart ? (
        <EmptyState
          illustration={<EmptyCartDrawing />}
          title={t.basket.empty}
          actions={
            <Link className={button()} href="/catalog" onClick={close}>
              {t.common.browseCatalog}
            </Link>
          }
        >
          {t.basket.emptyBody}
        </EmptyState>
      ) : (
        <div className="grid gap-4" aria-busy="true" aria-label={t.common.loading}>
          <div className="skeleton h-22" />
          <div className="skeleton h-22" />
        </div>
      )}
    </Sheet>
  );
}
