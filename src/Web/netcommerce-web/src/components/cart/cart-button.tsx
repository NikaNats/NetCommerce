'use client';

import { ShoppingBag } from 'lucide-react';

import { useCart } from '@/components/cart/cart-provider';
import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

/** Opens the cart panel. Without JavaScript it is a link to the cart page. */
export function CartButton() {
  const { t } = useI18n();
  const { cart, setDrawerOpen } = useCart();
  const count = cart?.count ?? 0;

  return (
    <a
      href="/basket"
      aria-label={count > 0 ? t.basket.open(count) : t.basket.title}
      aria-haspopup="dialog"
      className={iconButton({ className: 'relative' })}
      onClick={(event) => {
        event.preventDefault();
        setDrawerOpen(true);
      }}
    >
      <ShoppingBag size={20} strokeWidth={1.75} aria-hidden="true" />
      {count > 0 ? (
        <span
          aria-hidden="true"
          className="absolute top-0.5 right-0 flex h-4.5 min-w-4.5 items-center justify-center rounded-full bg-primary px-1 text-[0.6875rem] leading-none font-semibold text-on-primary tabular-nums"
        >
          {count > 99 ? '99+' : count}
        </span>
      ) : null}
    </a>
  );
}
