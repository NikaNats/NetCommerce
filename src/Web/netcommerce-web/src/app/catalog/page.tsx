import type { Metadata, Route } from 'next';
import { permanentRedirect } from 'next/navigation';

import { CatalogView } from '@/components/catalog/catalog-view';
import { getCategories } from '@/lib/api/catalog.server';
import { catalogHref, isIndexable, readFilters } from '@/lib/catalog/filters';
import { getI18n } from '@/lib/i18n/server';
import { firstParam, type SearchParams } from '@/lib/navigation/search-params';

interface PageProps {
  searchParams: Promise<SearchParams>;
}

export async function generateMetadata({ searchParams }: PageProps): Promise<Metadata> {
  const { t } = await getI18n();
  const filters = readFilters(await searchParams);
  const title = filters.search ? t.catalog.resultsFor(filters.search) : t.catalog.title;
  return {
    title: filters.page > 1 ? `${title}, ${t.common.page(filters.page)}` : title,
    description: t.meta.catalog,
    // A search or a price range is one of endless variations of this page.
    robots: isIndexable(filters) ? undefined : { index: false, follow: true },
    alternates: { canonical: catalogHref(null, { page: filters.page }) },
  };
}

/** Every product, or the results of a search. */
export default async function CatalogPage({ searchParams }: PageProps) {
  const params = await searchParams;
  const filters = readFilters(params);

  // The filter used to be ?categoryId=; those links now lead to the page of the category.
  const oldId = firstParam(params.categoryId);
  if (oldId) {
    const category = (await getCategories().catch(() => [])).find(({ id }) => id === oldId.toLowerCase());
    if (category) permanentRedirect(catalogHref(category, filters) as Route);
  }

  return <CatalogView filters={filters} />;
}
