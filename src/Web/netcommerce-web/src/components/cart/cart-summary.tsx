'use client';

import Link from 'next/link';

import { SignInLink } from '@/components/sign-in-link';
import { button } from '@/components/ui/button';
import { blocksOrder, type Cart } from '@/lib/cart/cart';
import { useI18n } from '@/lib/i18n/client';

/** The sum and the way to checkout. A visitor signs in first and keeps the cart. */
export function CartSummary({ cart, onNavigate }: { cart: Cart; onNavigate?: () => void }) {
  const { t, money } = useI18n();
  const blocked = blocksOrder(cart);

  return (
    <div className="grid gap-3">
      <div className="flex items-baseline justify-between gap-4">
        <span className="text-secondary text-fg-2">{t.basket.subtotal}</span>
        {cart.currency ? (
          <strong className="text-price text-lg!">{money(cart.subtotal, cart.currency)}</strong>
        ) : null}
      </div>
      <p className="text-caption text-fg-3">{cart.currency ? t.basket.deliveryNote : t.basket.mixedCurrency}</p>

      {blocked ? (
        <p className="notice" data-tone="warning">
          {t.basket.fixFirst}
        </p>
      ) : cart.signedIn ? (
        <Link className={button({ size: 'lg' })} href="/checkout" onClick={onNavigate}>
          {t.basket.checkout}
        </Link>
      ) : (
        <>
          <SignInLink className={button({ size: 'lg' })} returnTo="/checkout">
            {t.basket.signInToOrder}
          </SignInLink>
          <p className="text-caption text-fg-3">{t.basket.signInNote}</p>
        </>
      )}
    </div>
  );
}
