'use client';

import { SlidersHorizontal } from 'lucide-react';
import { useRouter } from 'next/navigation';
import type { Route } from 'next';
import { useEffect, useRef, useState } from 'react';

import { CategoryLinks, PriceFields, type CategoryLink } from '@/components/catalog/filter-fields';
import { button, Button } from '@/components/ui/button';
import { Sheet } from '@/components/ui/sheet';
import { filterQuery, readFilters, type CatalogFilters } from '@/lib/catalog/filters';
import { useI18n } from '@/lib/i18n/client';

const TYPING_PAUSE_MS = 300;

/** The filters on a phone or a tablet. The button says how many products the choice leaves. */
export function FilterSheet({
  basePath,
  filters,
  categoryId,
  links,
  total,
  appliedCount,
  currency,
}: {
  basePath: string;
  filters: CatalogFilters;
  categoryId: string | null;
  links: readonly CategoryLink[];
  total: number;
  appliedCount: number;
  currency: string;
}) {
  const { t } = useI18n();
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [count, setCount] = useState<number | null>(total);
  const form = useRef<HTMLFormElement>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  const request = useRef<AbortController>(undefined);
  useEffect(() => setCount(total), [total, open]);
  useEffect(
    () => () => {
      clearTimeout(timer.current);
      request.current?.abort();
    },
    [],
  );

  const chosen = (): CatalogFilters => {
    const typed = Object.fromEntries(new FormData(form.current!)) as Record<string, string>;
    const { minPrice, maxPrice } = readFilters(typed);
    return { ...filters, minPrice, maxPrice, page: 1 };
  };

  const recount = () => {
    clearTimeout(timer.current);
    request.current?.abort();
    setCount(null);
    timer.current = setTimeout(async () => {
      const latest = new AbortController();
      request.current = latest;
      const query = new URLSearchParams(filterQuery(chosen()));
      if (categoryId) query.set('categoryId', categoryId);
      try {
        const response = await fetch(`/api/bff/search?${query}`, { signal: latest.signal });
        if (response.ok) setCount(((await response.json()) as { total: number }).total);
      } catch {
        // The button then has no number, and still works.
      }
    }, TYPING_PAUSE_MS);
  };

  const apply = (next: CatalogFilters) => {
    const query = filterQuery(next);
    setOpen(false);
    router.push((query ? `${basePath}?${query}` : basePath) as Route, { scroll: false });
  };

  return (
    <>
      <button type="button" className={button({ variant: 'secondary', className: 'px-3! text-sm!' })} aria-haspopup="dialog" onClick={() => setOpen(true)}>
        <SlidersHorizontal size={16} strokeWidth={1.75} aria-hidden="true" />
        {t.catalog.filters}
        {appliedCount > 0 ? <span className="tabular-nums">({appliedCount})</span> : null}
      </button>
      <Sheet
        open={open}
        onOpenChange={setOpen}
        side="bottom"
        title={t.catalog.filters}
        footer={
          <div className="flex gap-3">
            <Button
              variant="secondary"
              size="lg"
              onClick={() => apply({ ...filters, search: undefined, minPrice: undefined, maxPrice: undefined, page: 1 })}
            >
              {t.common.clearAll}
            </Button>
            <Button size="lg" className="flex-1" onClick={() => apply(chosen())}>
              {count === null ? t.catalog.apply : t.catalog.show(count)}
            </Button>
          </div>
        }
      >
        <form
          ref={form}
          onInput={recount}
          onSubmit={(event) => {
            event.preventDefault();
            apply(chosen());
          }}
        >
          <PriceFields filters={filters} t={t} currency={currency} />
          {/* Enter in a field submits, also with two fields. */}
          <button type="submit" className="hidden" />
        </form>
        <div className="mt-8">
          <CategoryLinks title={t.nav.categories} links={links} onNavigate={() => setOpen(false)} />
        </div>
      </Sheet>
    </>
  );
}
