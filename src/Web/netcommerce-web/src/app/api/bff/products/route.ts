import { getCardsByIds } from '@/lib/api/catalog.server';
import { isProductId } from '@/lib/catalog/products';
import { MAX_REMEMBERED } from '@/lib/client/limits';

/** Cards for the products this browser remembers: wishlist, comparison, recently viewed. */
export async function GET(request: Request): Promise<Response> {
  const ids = new URL(request.url).searchParams.getAll('id').filter(isProductId);
  return Response.json(await getCardsByIds([...new Set(ids)].slice(0, MAX_REMEMBERED)));
}
