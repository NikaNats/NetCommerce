'use client';

import Link from 'next/link';
import type { Route } from 'next';

import { useCart } from '@/components/cart/cart-provider';
import { ProductImage } from '@/components/catalog/product-image';
import { QuantitySelector } from '@/components/ui/quantity';
import { MAX_ITEM_QUANTITY } from '@/lib/basket/basket';
import type { CartLine } from '@/lib/cart/cart';
import { useI18n } from '@/lib/i18n/client';

/** One product in the drawer or on the cart page. */
export function CartItem({ line, onNavigate }: { line: CartLine; onNavigate?: () => void }) {
  const { t, money } = useI18n();
  const { setQuantity, remove, saveForLater } = useCart();
  const small = 'touch text-caption text-fg-2 underline decoration-line-3 underline-offset-4 hover:text-fg';

  return (
    <li className="grid grid-cols-[5.5rem_1fr] gap-4 border-b border-line py-5 first:pt-0 last:border-b-0">
      <Link
        href={line.href as Route}
        onClick={onNavigate}
        tabIndex={-1}
        aria-hidden="true"
        className="relative aspect-square overflow-hidden rounded-lg bg-muted"
      >
        <ProductImage src={line.imageUrl} alt="" sizes="96px" />
      </Link>

      <div className="grid min-w-0 content-start gap-2">
        <div className="flex items-start justify-between gap-3">
          <Link href={line.href as Route} onClick={onNavigate} className="min-w-0 text-[0.9375rem] leading-snug font-medium hover:underline">
            {line.name}
          </Link>
          <p className="shrink-0 text-[0.9375rem] font-semibold whitespace-nowrap tabular-nums">
            {money((Math.round(line.price * 100) * line.quantity) / 100, line.currency)}
          </p>
        </div>

        <LineIssue line={line} />

        <div className="mt-1 flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
          {line.issue === 'gone' || line.issue === 'sold-out' ? null : (
            <QuantitySelector
              size="sm"
              label={t.basket.quantityFor(line.name)}
              value={line.quantity}
              max={Math.min(line.available ?? MAX_ITEM_QUANTITY, MAX_ITEM_QUANTITY)}
              onChange={(quantity) => setQuantity(line, quantity)}
            />
          )}
          <span className="flex gap-4">
            {line.issue === 'gone' ? null : (
              <button type="button" className={small} onClick={() => saveForLater(line)}>
                {t.basket.saveForLater}
              </button>
            )}
            <button type="button" className={small} onClick={() => remove(line)}>
              {t.common.remove}
              <span className="sr-only">: {line.name}</span>
            </button>
          </span>
        </div>
      </div>
    </li>
  );
}

function LineIssue({ line }: { line: CartLine }) {
  const { t, money } = useI18n();
  const { acceptPrice, setQuantity } = useCart();
  if (!line.issue) return null;

  const action = 'touch font-medium underline underline-offset-4';
  return (
    <div className="notice px-3! py-2!" data-tone="warning" role="status">
      {line.issue === 'gone' ? t.basket.gone : null}
      {line.issue === 'sold-out' ? t.basket.soldOut : null}
      {line.issue === 'not-enough' ? (
        <>
          {t.basket.notEnough(line.available ?? 0)}{' '}
          <button type="button" className={action} onClick={() => setQuantity(line, line.available ?? 1)}>
            {t.basket.takeAvailable}
          </button>
        </>
      ) : null}
      {line.issue === 'price-changed' && line.currentPrice !== null ? (
        <>
          {t.basket.priceChanged(money(line.price, line.currency), money(line.currentPrice, line.currency))}{' '}
          <button type="button" className={action} onClick={() => acceptPrice(line)}>
            {t.basket.acceptPrice}
          </button>
        </>
      ) : null}
    </div>
  );
}
