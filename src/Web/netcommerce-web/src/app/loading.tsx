'use client';

import { GridSkeleton } from '@/components/catalog/grid-skeleton';
import { useI18n } from '@/lib/i18n/client';

/** Shown at once on every navigation, in the shape of a list of products. */
export default function Loading() {
  const { t } = useI18n();
  return (
    <main id="main" className="container-page page" aria-busy="true" aria-label={t.common.loading}>
      <div aria-hidden="true">
        <div className="skeleton h-10 w-56" />
        <GridSkeleton count={8} />
      </div>
    </main>
  );
}
