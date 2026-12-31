'use client';

import { useEffect, useRef, useState } from 'react';

import { useCart } from '@/components/cart/cart-provider';
import { Button } from '@/components/ui/button';
import { QuantitySelector } from '@/components/ui/quantity';
import { MAX_ITEM_QUANTITY } from '@/lib/basket/basket';
import { useI18n } from '@/lib/i18n/client';

/**
 * Quantity and the buy button. On a phone a bar with the same button stays at the bottom while
 * the real one is out of sight; the menu there gives way to it.
 */
export function BuyBox({
  productId,
  name,
  price,
  available,
}: {
  productId: string;
  name: string;
  price: string;
  /** Null when the stock is not known. */
  available: number | null;
}) {
  const { t } = useI18n();
  const { add } = useCart();
  const [quantity, setQuantity] = useState(1);
  const [adding, setAdding] = useState(false);
  const [buttonVisible, setButtonVisible] = useState(true);
  const box = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const observer = new IntersectionObserver(([entry]) => setButtonVisible(entry!.isIntersecting));
    observer.observe(box.current!);
    return () => observer.disconnect();
  }, []);

  const buy = async () => {
    setAdding(true);
    if (await add(productId, quantity)) setQuantity(1);
    setAdding(false);
  };

  return (
    <>
      <div ref={box} className="mt-4 flex flex-wrap gap-3">
        <QuantitySelector
          label={t.product.quantity}
          value={quantity}
          max={Math.min(available ?? MAX_ITEM_QUANTITY, MAX_ITEM_QUANTITY)}
          onChange={setQuantity}
        />
        <Button size="lg" className="min-w-44 flex-1" loading={adding} onClick={buy}>
          {adding ? t.product.adding : t.product.add}
        </Button>
      </div>

      {buttonVisible ? null : (
        <div
          data-sticky-buy
          className="fixed inset-x-0 bottom-0 z-40 flex animate-from-bottom items-center gap-4 border-t border-line-2 bg-raised px-(--page-padding) pt-3 pb-[max(0.75rem,env(safe-area-inset-bottom))] md:hidden"
        >
          <p className="min-w-0 flex-1">
            <span className="block truncate text-caption text-fg-2">{name}</span>
            <span className="text-price">{price}</span>
          </p>
          <Button size="lg" loading={adding} onClick={buy}>
            {t.product.add}
          </Button>
        </div>
      )}
    </>
  );
}
