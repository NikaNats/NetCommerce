import { apiFetch } from '@/lib/api/client.server';
import type { Shop } from '@/lib/shop/details';

const FRESH_FOR_MS = 60_000;

let known: { shop: Shop; readAt: number } | undefined;

/**
 * The shop's settings. Kept in memory for a minute, because nearly every page needs them and
 * they change only when the API restarts. While the API is down the last answer stays in use;
 * null means there has been none, and the caller must not guess.
 */
export async function getShop(): Promise<Shop | null> {
  if (known && Date.now() - known.readAt < FRESH_FOR_MS) return known.shop;

  try {
    // `revalidate` also makes the call anonymous.
    const shop = await apiFetch<Shop>('/api/v1/shop', { next: { revalidate: 60 } });
    known = { shop, readAt: Date.now() };
    return shop;
  } catch (cause) {
    console.error('[shop] settings could not be read', cause);
    return known?.shop ?? null;
  }
}
