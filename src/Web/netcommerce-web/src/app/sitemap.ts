import type { MetadataRoute } from 'next';

import { getCategories, searchProducts } from '@/lib/api/catalog.server';
import { browsableCategories, categoryHref } from '@/lib/catalog/categories';
import { MAX_PAGE_SIZE, productHref } from '@/lib/catalog/products';
import { siteOrigin } from '@/lib/config';

// The catalog lives in the API, which is not reachable while the image is built.
export const dynamic = 'force-dynamic';

/** 5,000 products. A larger catalog needs a sitemap index (Next's generateSitemaps). */
const MAX_PAGES = 50;

/** The public pages, the categories and every published product. */
export default async function sitemap(): Promise<MetadataRoute.Sitemap> {
  const pages = ['/', '/catalog', '/legal/terms', '/legal/returns', '/legal/privacy'];
  const [categories, products] = await Promise.all([getCategories(), productPaths()]);
  return [...pages, ...browsableCategories(categories).map(categoryHref), ...products].map((path) => ({ url: `${siteOrigin()}${path}` }));
}

async function productPaths(): Promise<string[]> {
  const paths: string[] = [];
  for (let page = 1; page <= MAX_PAGES; page += 1) {
    // An API outage fails the request, so crawlers keep the last good sitemap.
    const { items, pagination } = await searchProducts({ page, pageSize: MAX_PAGE_SIZE });
    paths.push(...items.map(productHref).filter((path) => path !== null));
    if (!pagination.hasNextPage) break;
  }
  return paths;
}
