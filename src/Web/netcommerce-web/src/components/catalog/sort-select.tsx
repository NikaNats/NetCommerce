'use client';

import { useRouter } from 'next/navigation';
import type { Route } from 'next';
import { useEffect, useRef, useTransition } from 'react';

import { filterQuery, type CatalogFilters } from '@/lib/catalog/filters';
import { PRODUCT_SORTS, type ProductSort } from '@/lib/catalog/products';
import { useI18n } from '@/lib/i18n/client';

export function SortSelect({ basePath, filters }: { basePath: string; filters: CatalogFilters }) {
  const { t } = useI18n();
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const select = useRef<HTMLSelectElement>(null);

  const sortBy = (sort: ProductSort) => {
    const query = filterQuery({ ...filters, sort, page: 1 });
    startTransition(() => router.push((query ? `${basePath}?${query}` : basePath) as Route, { scroll: false }));
  };

  // A choice made before the page became interactive had nobody listening to it.
  useEffect(() => {
    const chosen = select.current?.value;
    if (chosen && chosen !== filters.sort) sortBy(chosen as ProductSort);
  }, []);

  return (
    <select
      ref={select}
      // Keeps the browser from putting an earlier choice back, which would look like a new one.
      autoComplete="off"
      aria-label={t.catalog.sort}
      aria-busy={pending || undefined}
      value={filters.sort}
      onChange={(event) => sortBy(event.target.value as ProductSort)}
      className="input border-line-3! min-h-11! sm:w-auto! py-1.5! text-sm! max-sm:pl-3! max-sm:pr-8! lg:min-h-10!"
    >
      {PRODUCT_SORTS.map((sort) => (
        <option key={sort} value={sort}>
          {t.catalog.sorts[sort]}
        </option>
      ))}
    </select>
  );
}
