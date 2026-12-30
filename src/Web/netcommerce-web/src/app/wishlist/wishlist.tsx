'use client';

import Link from 'next/link';

import { ProductGrid } from '@/components/catalog/product-card';
import { GridSkeleton } from '@/components/catalog/grid-skeleton';
import { EmptyWishlistDrawing } from '@/components/illustrations';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { useRemembered, wishlist } from '@/lib/client/remembered';
import { useCards } from '@/lib/client/use-cards';
import { useI18n } from '@/lib/i18n/client';

export function Wishlist() {
  const i18n = useI18n();
  const { t } = i18n;
  const cards = useCards(useRemembered(wishlist));

  if (!cards) return <GridSkeleton />;
  if (cards.length === 0) {
    return (
      <EmptyState
        illustration={<EmptyWishlistDrawing />}
        title={t.wishlist.empty}
        actions={
          <Link className={button()} href="/catalog">
            {t.common.browseCatalog}
          </Link>
        }
      >
        {t.wishlist.emptyBody}
      </EmptyState>
    );
  }
  return (
    <div className="mt-8">
      <ProductGrid products={cards} i18n={i18n} heading="h2" />
    </div>
  );
}
