import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import { CatalogUnavailable, CatalogView } from '@/components/catalog/catalog-view';
import { getCategories } from '@/lib/api/catalog.server';
import { browsableCategories, type Category } from '@/lib/catalog/categories';
import { catalogHref, isIndexable, readFilters } from '@/lib/catalog/filters';
import { getI18n } from '@/lib/i18n/server';
import type { SearchParams } from '@/lib/navigation/search-params';

interface PageProps {
  params: Promise<{ category: string }>;
  searchParams: Promise<SearchParams>;
}

/** Undefined when there is no such category; throws when the catalog cannot be read. */
async function findCategory(params: PageProps['params']): Promise<Category | undefined> {
  const slug = decodeURIComponent((await params).category);
  return browsableCategories(await getCategories()).find((category) => category.slug === slug);
}

export async function generateMetadata({ params, searchParams }: PageProps): Promise<Metadata> {
  const { t } = await getI18n();
  try {
    const category = await findCategory(params);
    if (!category) return { title: t.notFound.short };
    const filters = readFilters(await searchParams);
    return {
      title: filters.page > 1 ? `${category.name}, ${t.common.page(filters.page)}` : category.name,
      description: category.description || t.meta.catalog,
      robots: isIndexable(filters) ? undefined : { index: false, follow: true },
      alternates: { canonical: catalogHref(category, { page: filters.page }) },
    };
  } catch {
    return { title: t.catalog.unavailable, robots: { index: false } };
  }
}

export default async function CategoryPage({ params, searchParams }: PageProps) {
  let category: Category | undefined;
  try {
    category = await findCategory(params);
  } catch (cause) {
    console.error('[catalog] categories could not be read', cause);
    return <CatalogUnavailable />;
  }
  if (!category) notFound();

  return <CatalogView category={category} filters={readFilters(await searchParams)} />;
}
