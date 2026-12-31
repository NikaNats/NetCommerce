'use client';

import { X } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';

import { GridSkeleton } from '@/components/catalog/grid-skeleton';
import { ProductImage } from '@/components/catalog/product-image';
import { QuickAdd } from '@/components/catalog/quick-add';
import { NoResultsDrawing } from '@/components/illustrations';
import { button, iconButton } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { comparison, useRemembered } from '@/lib/client/remembered';
import { useCards } from '@/lib/client/use-cards';
import { useI18n } from '@/lib/i18n/client';

/** Up to four products side by side, one line per feature. */
export function Comparison() {
  const { t, price } = useI18n();
  const cards = useCards(useRemembered(comparison));

  if (!cards) return <GridSkeleton />;
  if (cards.length === 0) {
    return (
      <EmptyState
        illustration={<NoResultsDrawing />}
        title={t.compare.empty}
        actions={
          <Link className={button()} href="/catalog">
            {t.common.browseCatalog}
          </Link>
        }
      >
        {t.compare.emptyBody}
      </EmptyState>
    );
  }

  const stockText = {
    'in-stock': t.product.inStock,
    'low-stock': t.product.lowStock,
    'out-of-stock': t.product.outOfStock,
    unknown: '—',
  };
  // Every feature that at least one of them has, in the order they first appear.
  const features = new Map<string, string>();
  for (const { attributes } of cards)
    for (const { key, displayName } of attributes ?? [])
      if (!features.has(key)) features.set(key, displayName || key);

  const rows = [
    { name: t.catalog.price, values: cards.map((card) => price(card.price, card.currency)) },
    { name: t.catalog.category, values: cards.map((card) => card.categoryName ?? '—') },
    { name: t.compare.stock, values: cards.map((card) => stockText[card.stock]) },
    ...[...features].map(([key, name]) => ({
      name,
      values: cards.map((card) => card.attributes?.find((attribute) => attribute.key === key)?.value ?? '—'),
    })),
  ];
  const label = 'sticky left-0 z-1 w-28 min-w-28 bg-bg pr-3! text-left text-caption font-normal! text-fg-3 md:w-44';

  return (
    <div className="table-scroll mt-8" role="region" aria-label={t.compare.title} tabIndex={0}>
      <table className="table">
        <thead>
          <tr>
            <th scope="col" className={label}>
              <span className="sr-only">{t.compare.feature}</span>
            </th>
            {cards.map((card) => (
              <th key={card.id} scope="col" className="min-w-40 whitespace-normal! align-top md:min-w-52">
                <div className="relative mb-3 aspect-square max-w-60 overflow-hidden rounded-lg bg-muted">
                  <ProductImage src={card.imageUrl} alt="" sizes="240px" />
                  <button
                    type="button"
                    className={iconButton({ className: 'absolute top-1 right-1 bg-bg' })}
                    aria-label={`${t.common.remove}: ${card.name}`}
                    onClick={() => comparison.remove(card.id)}
                  >
                    <X size={18} strokeWidth={1.75} aria-hidden="true" />
                  </button>
                </div>
                <Link href={card.href as Route} className="text-product text-fg hover:underline">
                  {card.name}
                </Link>
                <div className="mt-3">
                  {card.stock === 'out-of-stock' ? null : <QuickAdd productId={card.id} name={card.name} />}
                </div>
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map(({ name, values }) => (
            <tr key={name}>
              <th scope="row" className={label}>
                {name}
              </th>
              {values.map((value, at) => (
                <td key={cards[at]!.id} className="tabular-nums">
                  {value}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
