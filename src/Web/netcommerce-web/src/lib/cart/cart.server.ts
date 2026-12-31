import { cookies } from 'next/headers';

import {
  addBasketItem,
  getBasket,
  getProductById,
  getStockByProductIds,
  removeBasketItem,
  updateBasketItemQuantity,
} from '@/lib/api/catalog.server';
import { ApiError } from '@/lib/api/client.server';
import { newIdempotencyKey } from '@/lib/api/headers';
import { getSession } from '@/lib/auth/server-session';
import type { Cart, CartIssue, CartLine, GuestLine } from '@/lib/cart/cart';
import {
  addGuestLine,
  GUEST_CART_COOKIE,
  GUEST_CART_MAX_AGE_SECONDS,
  parseGuestCart,
  serializeGuestCart,
} from '@/lib/cart/guest-cart';
import { isPublished, primaryImage, productHref, type Product } from '@/lib/catalog/products';
import { siteOrigin } from '@/lib/config';
import { stockState, type Availability } from '@/lib/inventory/stock';

/**
 * One cart for the pages, whoever is shopping. With an account it is the basket in the API.
 * Without one it is a cookie that holds product ids and quantities, and it moves into the
 * account at sign-in (mergeGuestCart).
 */

/** Thrown when the guest cart has no room for another product. */
export class CartFullError extends Error {}

export async function readCart(): Promise<Cart> {
  return (await getSession()) ? readAccountCart() : readGuestCart();
}

async function readAccountCart(): Promise<Cart> {
  const basket = await getBasket();
  const items = basket.items.filter((item) => item.quantity > 0);
  const [products, stock] = await lookUp(items.map((item) => item.productId));

  const lines = items.map((item, at) =>
    toLine({
      productId: item.productId,
      quantity: item.quantity,
      price: item.price,
      product: products[at],
      stock: stock.get(item.productId) ?? null,
      fallback: { name: item.productName, sku: item.sku ?? null, currency: item.currency ?? null, imageUrl: item.imageUrl ?? null },
    }),
  );
  // The API's own total: a sum made here could differ from what checkout charges.
  return { ...summary(lines, true), subtotal: basket.totalPrice, currency: basket.currency ?? null };
}

async function readGuestCart(): Promise<Cart> {
  const saved = await guestLines();
  const [products, stock] = await lookUp(saved.map((line) => line.productId));
  // Only the catalog knows the names. Without it the cart must not look empty.
  if (products.includes(undefined)) throw new Error('the catalog could not be read');

  const lines = saved.map((line, at) =>
    toLine({
      ...line,
      product: products[at],
      stock: stock.get(line.productId) ?? null,
      fallback: { name: '', sku: null, currency: null, imageUrl: null },
    }),
  );
  // A product that no longer exists has nothing to show, not even a name.
  return summary(lines.filter((line) => line.name !== ''), false);
}

/** `undefined` means that the catalog could not be asked, which says nothing about the product. */
async function lookUp(ids: string[]): Promise<[(Product | null | undefined)[], Map<string, Availability>]> {
  return Promise.all([
    Promise.all(ids.map((id) => getProductById(id).catch(() => undefined))),
    getStockByProductIds(ids),
  ]);
}

function toLine({
  productId,
  quantity,
  price,
  product,
  stock,
  fallback,
}: GuestLine & {
  product: Product | null | undefined;
  stock: Availability | null;
  fallback: Pick<CartLine, 'name' | 'sku' | 'currency' | 'imageUrl'>;
}): CartLine {
  const gone = product === null || (product && !isPublished(product.status));
  const state = stockState(stock);

  let issue: CartIssue | null = null;
  if (gone) issue = 'gone';
  else if (state === 'out-of-stock') issue = 'sold-out';
  else if (stock && stock.availableQuantity < quantity) issue = 'not-enough';
  else if (product && product.price !== price) issue = 'price-changed';

  return {
    productId,
    quantity,
    price,
    name: product?.name ?? fallback.name,
    sku: product?.sku ?? fallback.sku,
    currency: fallback.currency ?? product?.currency ?? null,
    imageUrl: (product ? primaryImage(product.images)?.url : null) ?? fallback.imageUrl,
    href: (product && productHref(product)) || `/products/id/${productId}`,
    stock: state,
    available: stock?.availableQuantity ?? null,
    issue,
    currentPrice: issue === 'price-changed' ? product!.price : null,
  };
}

function summary(lines: CartLine[], signedIn: boolean): Cart {
  const currencies = new Set(lines.map((line) => line.currency));
  return {
    lines,
    signedIn,
    count: lines.reduce((sum, line) => sum + line.quantity, 0),
    // In hundredths, because 0.1 + 0.2 is not 0.3.
    subtotal: lines.reduce((sum, line) => sum + Math.round(line.price * 100) * line.quantity, 0) / 100,
    currency: currencies.size === 1 ? [...currencies][0]! : null,
  };
}

export async function addToCart(productId: string, quantity: number): Promise<void> {
  if (await getSession()) {
    // A new key for every submission: the API adds to the line, so a repeat would double it.
    await addBasketItem({ productId, quantity }, newIdempotencyKey());
    return;
  }

  const product = await getProductById(productId);
  if (!product || !isPublished(product.status)) throw new ApiError('no such product', 404, 'guest-cart');
  const lines = addGuestLine(await guestLines(), { productId, quantity, price: product.price });
  if (!lines) throw new CartFullError();
  await saveGuestLines(lines);
}

/** Also takes over the current price of the product, like the API does. */
export async function setCartQuantity(productId: string, quantity: number): Promise<void> {
  if (await getSession()) {
    await updateBasketItemQuantity(productId, quantity, newIdempotencyKey());
    return;
  }

  const product = await getProductById(productId);
  const lines = await guestLines();
  await saveGuestLines(
    lines.map((line) =>
      line.productId === productId ? { productId, quantity, price: product?.price ?? line.price } : line,
    ),
  );
}

export async function removeFromCart(productId: string): Promise<void> {
  if (await getSession()) {
    await removeBasketItem(productId, newIdempotencyKey());
    return;
  }
  await saveGuestLines((await guestLines()).filter((line) => line.productId !== productId));
}

/**
 * Moves the visitor's cart into the account that has just signed in. A product that is no
 * longer sold is dropped. Anything else that fails stays in the cookie for the next sign-in,
 * and never stops the sign-in itself.
 */
export async function mergeGuestCart(): Promise<void> {
  const lines = await guestLines();
  if (lines.length === 0) return;

  const left: GuestLine[] = [];
  for (const line of lines) {
    try {
      await addBasketItem({ productId: line.productId, quantity: line.quantity }, newIdempotencyKey());
    } catch (cause) {
      if (cause instanceof ApiError && cause.status === 404) continue;
      console.error('[cart] a guest line could not be moved into the account', cause);
      left.push(line);
    }
  }
  await saveGuestLines(left);
}

async function guestLines(): Promise<GuestLine[]> {
  return parseGuestCart((await cookies()).get(GUEST_CART_COOKIE)?.value);
}

async function saveGuestLines(lines: GuestLine[]): Promise<void> {
  const store = await cookies();
  if (lines.length === 0) {
    store.delete(GUEST_CART_COOKIE);
    return;
  }
  store.set(GUEST_CART_COOKIE, serializeGuestCart(lines), {
    httpOnly: true,
    sameSite: 'lax',
    secure: siteOrigin().startsWith('https:'),
    path: '/',
    maxAge: GUEST_CART_MAX_AGE_SECONDS,
  });
}
