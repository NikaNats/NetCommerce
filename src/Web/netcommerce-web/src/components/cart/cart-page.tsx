'use client';

import Link from 'next/link';

import { CartItem } from '@/components/cart/cart-item';
import { useCart } from '@/components/cart/cart-provider';
import { CartSummary } from '@/components/cart/cart-summary';
import { EmptyCartDrawing } from '@/components/illustrations';
import { SignInLink } from '@/components/sign-in-link';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import type { Cart } from '@/lib/cart/cart';
import { useI18n } from '@/lib/i18n/client';

/** The cart page. `initial` comes with the page; the shared cart takes over once it is loaded. */
export function CartPage({ initial, deliveryNote }: { initial: Cart; deliveryNote: string | null }) {
  const { t } = useI18n();
  const cart = useCart().cart ?? initial;

  if (cart.lines.length === 0) {
    return (
      <EmptyState
        heading="h1"
        illustration={<EmptyCartDrawing />}
        title={t.basket.empty}
        actions={
          <>
            <Link className={button()} href="/catalog">
              {t.common.browseCatalog}
            </Link>
            {cart.signedIn ? null : (
              <SignInLink className={button({ variant: 'secondary' })} returnTo="/basket">
                {t.common.signIn}
              </SignInLink>
            )}
          </>
        }
      >
        <p>{t.basket.emptyBody}</p>
        {cart.signedIn ? null : <p>{t.basket.guestNote}</p>}
      </EmptyState>
    );
  }

  return (
    <>
      <h1>
        {t.basket.title} <span className="font-normal text-fg-3 tabular-nums">{cart.count}</span>
      </h1>
      <div className="mt-8 grid gap-10 lg:grid-cols-[1fr_22rem] lg:gap-16">
        <ul aria-label={t.basket.caption}>
          {cart.lines.map((line) => (
            <CartItem key={line.productId} line={line} />
          ))}
        </ul>
        <aside className="grid content-start gap-4 lg:sticky lg:top-24 lg:self-start">
          <div className="rounded-xl bg-subtle p-5 md:p-6">
            <CartSummary cart={cart} />
          </div>
          {deliveryNote ? <p className="text-caption text-fg-3">{deliveryNote}</p> : null}
          <Link className="link justify-self-start text-sm" href="/catalog">
            {t.basket.continue}
          </Link>
        </aside>
      </div>
    </>
  );
}
