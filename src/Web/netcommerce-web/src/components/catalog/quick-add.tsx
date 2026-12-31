'use client';

import { Plus } from 'lucide-react';
import { useState } from 'react';

import { useCart } from '@/components/cart/cart-provider';
import { button, Spinner } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

/**
 * Adds one piece straight from a card. On a photo it is a small square that is always there on a
 * phone, and a wide button that comes with the pointer or the focus where there is a mouse.
 */
export function QuickAdd({ productId, name, onPhoto = false }: { productId: string; name: string; onPhoto?: boolean }) {
  const { t } = useI18n();
  const { add } = useCart();
  const [adding, setAdding] = useState(false);

  return (
    <button
      type="button"
      className={button({
        variant: onPhoto ? 'secondary' : 'subtle',
        size: onPhoto ? 'md' : 'sm',
        className: onPhoto
          ? 'absolute right-2 bottom-2 z-1 border-transparent max-md:px-3 md:text-sm hover-none:w-11 hover-none:px-0! hover-device:left-2 ' +
            'hover-device:opacity-0 hover-device:transition-[opacity,background-color,scale] hover-device:group-hover:opacity-100 ' +
            'hover-device:focus-visible:opacity-100 hover-device:aria-busy:opacity-100'
          : '@max-[14.5rem]:size-9 @max-[14.5rem]:p-0',
      })}
      aria-label={t.product.addNamed(name)}
      aria-busy={adding || undefined}
      disabled={adding}
      onClick={async () => {
        setAdding(true);
        await add(productId, 1);
        setAdding(false);
      }}
    >
      {adding ? <Spinner /> : <Plus size={onPhoto ? 18 : 16} strokeWidth={1.75} aria-hidden="true" />}
      <span className={onPhoto ? 'hover-none:sr-only' : '@max-[14.5rem]:sr-only'}>{t.product.quickAdd}</span>
    </button>
  );
}
