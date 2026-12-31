import { LayoutGrid, List, X } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';
import { clsx } from 'clsx';

import { Breadcrumbs } from '@/components/breadcrumbs';
import { CategoryLinks, PriceFields } from '@/components/catalog/filter-fields';
import { FilterSheet } from '@/components/catalog/filter-sheet';
import { ProductGrid } from '@/components/catalog/product-card';
import { ProductImage } from '@/components/catalog/product-image';
import { SortSelect } from '@/components/catalog/sort-select';
import { NoResultsDrawing } from '@/components/illustrations';
import { Pager } from '@/components/pager';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { getCategories, searchCards } from '@/lib/api/catalog.server';
import { categoryPath, subcategories, topCategories, type Category } from '@/lib/catalog/categories';
import { catalogHref, type CatalogFilters } from '@/lib/catalog/filters';
import type { I18n } from '@/lib/i18n';
import { getI18n } from '@/lib/i18n/server';
import { catalogCrumbs } from '@/lib/seo/json-ld';
import { getShop } from '@/lib/shop/shop.server';

/** Divides by 2, 3 and 4, so that the last row of a full page is full too. */
const PAGE_SIZE = 24;
const PRICE_CURRENCY = 'GEL';

/** The catalog or one category: filters on the side, products next to them. */
export async function CatalogView({ category, filters }: { category?: Category; filters: CatalogFilters }) {
  const i18n = await getI18n();
  const { t } = i18n;
  const [categories, results, shop] = await Promise.all([
    // Products are useful without the category list.
    getCategories().catch((): Category[] => []),
    searchCards({
      searchTerm: filters.search,
      categoryId: category?.id,
      minPrice: filters.minPrice,
      maxPrice: filters.maxPrice,
      sort: filters.sort,
      page: filters.page,
      pageSize: PAGE_SIZE,
    }).catch((cause: unknown) => {
      console.error('[catalog] products could not be read', cause);
      return null;
    }),
    getShop(),
  ]);
  if (!results) return <CatalogUnavailable search={filters.search} />;

  const path = category ? categoryPath(categories, category.id) : [];
  const children = category ? subcategories(categories, category.id) : [];
  // A category without subcategories shows its neighbours, so that switching is one step.
  const parent = path.at(children.length > 0 ? -1 : -2);
  const siblings = parent ? subcategories(categories, parent.id) : topCategories(categories);
  const links = [
    { name: parent ? parent.name : t.catalog.allCategories, slug: parent?.slug ?? null },
    ...siblings.map(({ name, slug }) => ({ name, slug })),
  ].map(({ name, slug }) => ({
    name,
    href: catalogHref(slug ? { slug } : null, { ...filters, page: 1 }),
    current: slug === (category?.slug ?? null),
  }));

  const total = results.pagination.totalCount;
  const heading = filters.search ? t.catalog.resultsFor(filters.search) : (category?.name ?? t.catalog.title);
  const basePath = catalogHref(category);
  const applied = appliedFilters(category, filters, i18n);
  // Somebody who searches, filters or turns the page wants the products, not the opening.
  const photo = applied.length > 0 || filters.page > 1 ? null : category?.imageUrl;

  return (
    <main id="main" className="container-page page">
      {category ? <Breadcrumbs steps={catalogCrumbs(t.catalog.title, path)} /> : null}
      <header
        className={clsx(
          category && 'mt-4',
          photo
            ? 'grid overflow-hidden bg-muted max-md:-mx-(--page-padding) md:grid-cols-2 md:rounded-2xl'
            : 'max-w-3xl',
        )}
      >
        <div className={clsx(photo && 'px-(--page-padding) py-6 md:self-center md:px-8 lg:px-10')}>
          <h1>{heading}</h1>
          {category?.description ? <p className="mt-3 text-lead text-fg-2">{category.description}</p> : null}
        </div>
        {photo ? (
          <div className="relative aspect-[2/1] max-md:order-first md:aspect-auto md:h-72 lg:h-80">
            <ProductImage src={photo} alt="" sizes="(min-width: 1440px) 672px, (min-width: 768px) 48vw, 100vw" eager className="object-[50%_65%] outline-none" />
          </div>
        ) : null}
      </header>

      <div className="mt-8 lg:grid lg:grid-cols-[15.5rem_1fr] lg:gap-8">
        <aside className="-ml-2 hidden lg:block" aria-label={t.catalog.filters}>
          <div className="sticky top-24 grid max-h-[calc(100dvh-7rem)] gap-8 overflow-y-auto px-2 pb-4">
            {categories.length > 0 ? <CategoryLinks title={t.nav.categories} links={links} /> : null}
            <form action={basePath} method="get" className="grid gap-3">
              <KeptFilters filters={filters} />
              <PriceFields filters={filters} t={t} currency={PRICE_CURRENCY} />
              <button type="submit" className={button({ variant: 'secondary' })}>
                {t.catalog.apply}
              </button>
              {shop?.vatRegistered ? <p className="text-caption text-fg-3">{t.common.vatIncluded}</p> : null}
            </form>
          </div>
        </aside>

        <section aria-label={heading} className="min-w-0">
          <div className="sticky top-(--header-height) z-10 -mx-(--page-padding) flex min-h-12 items-center gap-2 border-b border-line-2 bg-bg px-(--page-padding) py-2 max-sm:grid max-sm:grid-cols-2 lg:static lg:mx-0 lg:border-0 lg:px-0 lg:py-0">
            <p role="status" className="mr-auto text-secondary whitespace-nowrap text-fg-2 tabular-nums max-sm:order-1 max-sm:col-span-2">
              {t.catalog.count(total)}
            </p>
            <div className="grid lg:hidden">
              <FilterSheet
                basePath={basePath}
                filters={filters}
                categoryId={category?.id ?? null}
                links={links}
                total={total}
                appliedCount={applied.length}
                currency={PRICE_CURRENCY}
              />
            </div>
            <SortSelect
              basePath={basePath}
              filters={filters}
            />
            <ViewSwitch category={category} filters={filters} i18n={i18n} />
          </div>

          {applied.length > 0 ? (
            <ul aria-label={t.catalog.applied} className="mt-4 flex flex-wrap items-center gap-2">
              {applied.map(({ name, href }) => (
                <li key={name}>
                  <Link
                    href={href as Route}
                    aria-label={t.catalog.removeFilter(name)}
                    className="touch inline-flex min-h-8 items-center gap-1.5 rounded-sm bg-muted px-2.5 text-caption transition-colors hover:bg-active"
                  >
                    {name}
                    <X size={14} strokeWidth={1.75} aria-hidden="true" />
                  </Link>
                </li>
              ))}
              <li>
                <Link
                  href={catalogHref(category, { sort: filters.sort, view: filters.view }) as Route}
                  className="link touch ml-1 text-caption"
                >
                  {t.common.clearAll}
                </Link>
              </li>
            </ul>
          ) : null}

          <div className="mt-6">
            {results.items.length > 0 ? (
              <ProductGrid
                products={results.items}
                i18n={i18n}
                layout={filters.view}
                narrow
                eagerCount={filters.view === 'grid' ? 4 : 2}
                heading="h2"
              />
            ) : (
              <EmptyState
                illustration={<NoResultsDrawing />}
                title={t.catalog.empty}
                actions={
                  <Link className={button({ variant: 'secondary' })} href="/catalog">
                    {t.common.browseCatalog}
                  </Link>
                }
              >
                {t.catalog.emptyBody}
              </EmptyState>
            )}
          </div>

          <Pager
            pagination={results.pagination}
            hrefFor={(page) => catalogHref(category, { ...filters, page })}
            label={t.catalog.pages}
          />
        </section>
      </div>
    </main>
  );
}

/** Shown when the products could not be read: an outage is not an empty shop. */
export async function CatalogUnavailable({ search }: { search?: string }) {
  const { t } = await getI18n();
  return (
    <main id="main" className="container-page page stack">
      <h1>{t.catalog.title}</h1>
      <div className="notice max-w-xl" role="alert">
        <strong>{t.catalog.unavailable}</strong>
        {t.catalog.unavailableBody}
      </div>
      <form action="/catalog" method="get" role="search" className="toolbar max-w-xl">
        <label className="field">
          <span className="field-label">{t.common.search}</span>
          <input type="search" name="q" defaultValue={search} placeholder={t.catalog.searchPlaceholder} />
        </label>
        <button type="submit" className={button({ variant: 'secondary', size: 'lg' })}>
          {t.common.tryAgain}
        </button>
      </form>
    </main>
  );
}

/** What the price form must not lose when it is submitted. */
function KeptFilters({ filters }: { filters: CatalogFilters }) {
  return (
    <>
      {filters.search ? <input type="hidden" name="q" value={filters.search} /> : null}
      {filters.sort !== 'default' ? <input type="hidden" name="sort" value={filters.sort} /> : null}
      {filters.view === 'list' ? <input type="hidden" name="view" value="list" /> : null}
    </>
  );
}

function appliedFilters(category: Category | undefined, filters: CatalogFilters, { t, price }: I18n) {
  const applied: { name: string; href: string }[] = [];
  const without = (changes: Partial<CatalogFilters>) => catalogHref(category, { ...filters, page: 1, ...changes });

  if (filters.search) applied.push({ name: `“${filters.search}”`, href: without({ search: undefined }) });
  const { minPrice, maxPrice } = filters;
  if (minPrice !== undefined || maxPrice !== undefined) {
    const from = minPrice === undefined ? null : price(minPrice, PRICE_CURRENCY);
    const to = maxPrice === undefined ? null : price(maxPrice, PRICE_CURRENCY);
    applied.push({
      name: from && to ? t.catalog.priceRange(from, to) : from ? t.catalog.priceAtLeast(from) : t.catalog.priceAtMost(to!),
      href: without({ minPrice: undefined, maxPrice: undefined }),
    });
  }
  return applied;
}

function ViewSwitch({
  category,
  filters,
  i18n: { t },
}: {
  category?: Category;
  filters: CatalogFilters;
  i18n: I18n;
}) {
  const views = [
    { view: 'grid', label: t.catalog.grid, Icon: LayoutGrid },
    { view: 'list', label: t.catalog.list, Icon: List },
  ] as const;
  return (
    <div role="group" aria-label={t.catalog.view} className="hidden gap-0.5 sm:flex">
      {views.map(({ view, label, Icon }) => (
        <Link
          key={view}
          href={catalogHref(category, { ...filters, view }) as Route}
          replace
          scroll={false}
          aria-label={label}
          aria-current={filters.view === view ? 'true' : undefined}
          className={clsx(
            'flex size-11 items-center justify-center rounded-md transition-colors lg:size-10',
            filters.view === view ? 'bg-muted text-fg' : 'text-fg-3 hover:bg-hover hover:text-fg',
          )}
        >
          <Icon size={18} strokeWidth={1.75} aria-hidden="true" />
        </Link>
      ))}
    </div>
  );
}
