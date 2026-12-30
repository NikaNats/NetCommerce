import { ApiError } from '@/lib/api/client.server';
import { readCart } from '@/lib/cart/cart.server';

/** The visitor's cart, read by the header after the page is shown. */
export async function GET(): Promise<Response> {
  try {
    return Response.json(await readCart(), { headers: { 'Cache-Control': 'no-store' } });
  } catch (cause) {
    const status = cause instanceof ApiError && cause.status === 401 ? 401 : 503;
    if (status === 503) console.error('[cart] could not be read', cause);
    return Response.json({ error: 'The cart is not available.' }, { status });
  }
}
