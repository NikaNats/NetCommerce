import { isValidQuantity, MAX_ITEM_QUANTITY } from '@/lib/basket/basket';
import type { GuestLine } from '@/lib/cart/cart';
import { isGuid } from '@/lib/validation/guid';

export const GUEST_CART_COOKIE = 'nc_guest_cart';

export const GUEST_CART_MAX_AGE_SECONDS = 60 * 60 * 24 * 30;

/** A cookie holds about 4 KB; a line takes about 50 bytes. */
export const MAX_GUEST_LINES = 40;

/**
 * Reads the cookie. The visitor can edit it, so every line is checked. Nothing in it is
 * trusted: names and prices come from the catalog, and an order is priced by the API.
 */
export function parseGuestCart(value: string | undefined): GuestLine[] {
  if (!value) return [];
  let raw: unknown;
  try {
    raw = JSON.parse(value);
  } catch {
    return [];
  }
  if (!Array.isArray(raw)) return [];

  const lines = new Map<string, GuestLine>();
  for (const entry of raw) {
    if (!Array.isArray(entry)) continue;
    const [productId, quantity, price] = entry as unknown[];
    if (typeof productId !== 'string' || !isGuid(productId)) continue;
    if (typeof quantity !== 'number' || !isValidQuantity(quantity)) continue;
    if (typeof price !== 'number' || !(price >= 0)) continue;
    lines.set(productId, { productId, quantity, price });
  }
  return [...lines.values()].slice(0, MAX_GUEST_LINES);
}

export function serializeGuestCart(lines: readonly GuestLine[]): string {
  return JSON.stringify(lines.map((line) => [line.productId, line.quantity, line.price]));
}

/** Null when the cart has no room for another product. */
export function addGuestLine(lines: readonly GuestLine[], added: GuestLine): GuestLine[] | null {
  const existing = lines.find((line) => line.productId === added.productId);
  if (!existing) return lines.length >= MAX_GUEST_LINES ? null : [...lines, added];

  const quantity = Math.min(existing.quantity + added.quantity, MAX_ITEM_QUANTITY);
  return lines.map((line) => (line === existing ? { ...added, quantity } : line));
}
