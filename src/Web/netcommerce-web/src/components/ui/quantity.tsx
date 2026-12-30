'use client';

import { Minus, Plus } from 'lucide-react';
import { clsx } from 'clsx';

import { MAX_ITEM_QUANTITY, MIN_ITEM_QUANTITY } from '@/lib/basket/basket';
import { useI18n } from '@/lib/i18n/client';

/** Minus, the number, plus. The number can also be typed. */
export function QuantitySelector({
  value,
  onChange,
  max = MAX_ITEM_QUANTITY,
  label,
  size = 'md',
}: {
  value: number;
  onChange: (quantity: number) => void;
  max?: number;
  label: string;
  size?: 'sm' | 'md';
}) {
  const { t } = useI18n();
  const step = clsx(
    'flex h-full items-center justify-center rounded-md transition-colors hover:bg-hover disabled:pointer-events-none disabled:opacity-35',
    size === 'sm' ? 'w-10' : 'w-11',
  );
  const set = (quantity: number) =>
    onChange(Math.min(Math.max(quantity, MIN_ITEM_QUANTITY), Math.max(max, MIN_ITEM_QUANTITY)));

  return (
    <div
      role="group"
      aria-label={label}
      className={clsx('inline-flex items-center rounded-md border border-field', size === 'sm' ? 'h-10' : 'h-12')}
    >
      <button type="button" className={step} aria-label={t.product.less} disabled={value <= 1} onClick={() => set(value - 1)}>
        <Minus size={16} strokeWidth={1.75} aria-hidden="true" />
      </button>
      <input
        className="h-full w-10 bg-transparent text-center tabular-nums"
        inputMode="numeric"
        aria-label={label}
        value={value}
        onFocus={(event) => event.target.select()}
        onChange={(event) => {
          const typed = Number.parseInt(event.target.value, 10);
          if (Number.isInteger(typed)) set(typed);
        }}
      />
      <button type="button" className={step} aria-label={t.product.more} disabled={value >= max} onClick={() => set(value + 1)}>
        <Plus size={16} strokeWidth={1.75} aria-hidden="true" />
      </button>
    </div>
  );
}
