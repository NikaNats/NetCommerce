import { categoryHref, type Category } from '@/lib/catalog/categories';
import { PRODUCT_SORTS, type ProductSort } from '@/lib/catalog/products';
import { firstParam, pageNumber, type SearchParams } from '@/lib/navigation/search-params';

export type CatalogView = 'grid' | 'list';

/**
 * Everything the shopper chose on a catalog page. It lives in the address, so a filtered list
 * can be shared, bookmarked and reached again with the back button.
 */
export interface CatalogFilters {
  search?: string;
  minPrice?: number;
  maxPrice?: number;
  sort: ProductSort;
  view: CatalogView;
  page: number;
}

const MAX_SEARCH_LENGTH = 100;

/** Anything else than a price is ignored: the query string can hold any text. */
function price(value: string | string[] | undefined): number | undefined {
  const text = firstParam(value)?.trim().replace(',', '.');
  if (!text) return undefined;
  const amount = Number(text);
  return Number.isFinite(amount) && amount >= 0 && amount < 1e9 ? amount : undefined;
}

export function readFilters(params: SearchParams): CatalogFilters {
  const sort = firstParam(params.sort);
  let minPrice = price(params.min);
  let maxPrice = price(params.max);
  // Typed the wrong way round: the shopper means the range between the two.
  if (minPrice !== undefined && maxPrice !== undefined && minPrice > maxPrice)
    [minPrice, maxPrice] = [maxPrice, minPrice];

  return {
    search: firstParam(params.q)?.trim().slice(0, MAX_SEARCH_LENGTH) || undefined,
    minPrice,
    maxPrice,
    sort: PRODUCT_SORTS.find((known) => known === sort) ?? 'default',
    view: firstParam(params.view) === 'list' ? 'list' : 'grid',
    page: pageNumber(params.page),
  };
}

/** The query string of the filters, without defaults and in a fixed order. */
export function filterQuery(filters: Partial<CatalogFilters>): string {
  const query = new URLSearchParams();
  if (filters.search) query.set('q', filters.search);
  if (filters.minPrice !== undefined) query.set('min', String(filters.minPrice));
  if (filters.maxPrice !== undefined) query.set('max', String(filters.maxPrice));
  if (filters.sort && filters.sort !== 'default') query.set('sort', filters.sort);
  if (filters.view === 'list') query.set('view', 'list');
  if (filters.page && filters.page > 1) query.set('page', String(filters.page));
  return query.toString();
}

export function catalogHref(
  category: Pick<Category, 'slug'> | null | undefined,
  filters: Partial<CatalogFilters> = {},
): string {
  const query = filterQuery(filters);
  const path = category ? categoryHref(category) : '/catalog';
  return query ? `${path}?${query}` : path;
}

/** A page a search engine should list: the plain catalog or a category, not a filtered view. */
export function isIndexable(filters: CatalogFilters): boolean {
  return (
    !filters.search &&
    filters.minPrice === undefined &&
    filters.maxPrice === undefined &&
    filters.sort === 'default' &&
    filters.view === 'grid'
  );
}
