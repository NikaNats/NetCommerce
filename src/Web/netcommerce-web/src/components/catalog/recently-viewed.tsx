'use client';

import { useEffect, useMemo } from 'react';

import { ProductGrid } from '@/components/catalog/product-card';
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
      <ProductGrid products={cards} i18n={i18n} />
    </Section>
  );
}

/** Remembers that this product was opened. */
export function RememberViewed({ productId }: { productId: string }) {
  useEffect(() => recentlyViewed.add(productId), [productId]);
  return null;
}
