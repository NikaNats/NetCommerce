'use client';

import { useRouter } from 'next/navigation';
import type { Route } from 'next';
import { useTransition } from 'react';

import { filterQuery, type CatalogFilters } from '@/lib/catalog/filters';
import { PRODUCT_SORTS, type ProductSort } from '@/lib/catalog/products';
import { useI18n } from '@/lib/i18n/client';

export function SortSelect({ basePath, filters }: { basePath: string; filters: CatalogFilters }) {
  const { t } = useI18n();
  const router = useRouter();
  const [pending, startTransition] = useTransition();

  return (
    <select
      aria-label={t.catalog.sort}
      aria-busy={pending || undefined}
      value={filters.sort}
      onChange={(event) => {
        const query = filterQuery({ ...filters, sort: event.target.value as ProductSort, page: 1 });
        startTransition(() => router.push((query ? `${basePath}?${query}` : basePath) as Route, { scroll: false }));
      }}
      className="input min-h-11! sm:w-auto! py-1.5! text-sm! max-sm:pl-3! max-sm:pr-8! lg:min-h-10!"
    >
      {PRODUCT_SORTS.map((sort) => (
        <option key={sort} value={sort}>
          {t.catalog.sorts[sort]}
        </option>
      ))}
    </select>
  );
}
