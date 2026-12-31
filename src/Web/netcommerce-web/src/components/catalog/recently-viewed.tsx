'use client';

import { useEffect, useMemo } from 'react';

import { ProductRow } from '@/components/catalog/product-row';
import { Section } from '@/components/section';
import { recentlyViewed, useRemembered } from '@/lib/client/remembered';
import { useCards } from '@/lib/client/use-cards';
import { useI18n } from '@/lib/i18n/client';

const SHOWN = 4;

/** Products opened before in this browser. Renders nothing until there are some. */
export function RecentlyViewed({ except }: { except?: string }) {
  const i18n = useI18n();
  const ids = useRemembered(recentlyViewed);
  const shown = useMemo(() => ids?.filter((id) => id !== except).slice(0, SHOWN) ?? null, [ids, except]);
  const cards = useCards(shown);
  if (!cards || cards.length === 0) return null;

  return (
    <Section title={i18n.t.recentlyViewed.title}>
      <ul className="grid gap-x-6 gap-y-2 sm:grid-cols-2 lg:grid-cols-4">
        {cards.map((product) => (
          <li key={product.id}>
            <ProductRow product={product} i18n={i18n} />
          </li>
        ))}
      </ul>
    </Section>
  );
}

/** Remembers that this product was opened. */
export function RememberViewed({ productId }: { productId: string }) {
  useEffect(() => recentlyViewed.add(productId), [productId]);
  return null;
}
