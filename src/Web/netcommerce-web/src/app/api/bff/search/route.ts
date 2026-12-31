import { searchCards } from '@/lib/api/catalog.server';
import { isCategoryId } from '@/lib/catalog/categories';
import { readFilters } from '@/lib/catalog/filters';

const SUGGESTIONS = 6;

/**
 * Products for the search window, and the number of matches for the filter panel. Takes the
 * same parameters as a catalog page.
 */
export async function GET(request: Request): Promise<Response> {
  const params = new URL(request.url).searchParams;
  const { search, minPrice, maxPrice } = readFilters(Object.fromEntries(params));
  const categoryId = params.get('categoryId') ?? '';

  try {
    const { items, pagination } = await searchCards({
      searchTerm: search,
      categoryId: isCategoryId(categoryId) ? categoryId : undefined,
      minPrice,
      maxPrice,
      pageSize: SUGGESTIONS,
    });
    return Response.json({ products: items, total: pagination.totalCount });
  } catch (cause) {
    console.error('[search] suggestions failed', cause);
    return Response.json({ error: 'Search is not available.' }, { status: 503 });
  }
}
