'use client';

import { Plus } from 'lucide-react';
import { useState } from 'react';

import { useCart } from '@/components/cart/cart-provider';
import { button, Spinner } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

/** Adds one piece straight from a card. Always visible: a phone has no hover. */
export function QuickAdd({ productId, name }: { productId: string; name: string }) {
  const { t } = useI18n();
  const { add } = useCart();
  const [adding, setAdding] = useState(false);

  return (
    <button
      type="button"
      className={button({ variant: 'subtle', size: 'sm', className: '@max-[14.5rem]:size-9 @max-[14.5rem]:p-0' })}
      aria-label={t.product.addNamed(name)}
      disabled={adding}
      onClick={async () => {
        setAdding(true);
        await add(productId, 1);
        setAdding(false);
      }}
    >
      {adding ? <Spinner /> : <Plus size={16} strokeWidth={1.75} aria-hidden="true" />}
      <span className="@max-[14.5rem]:sr-only">{t.product.quickAdd}</span>
    </button>
  );
}
