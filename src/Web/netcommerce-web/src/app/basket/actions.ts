'use server';

import { revalidatePath } from 'next/cache';

import { actionErrorMessage } from '@/lib/api/action-error';
import { ApiError } from '@/lib/api/client.server';
import { isValidQuantity } from '@/lib/basket/basket';
import type { Cart } from '@/lib/cart/cart';
import {
  addToCart,
  CartFullError,
  readCart,
  removeFromCart,
  setCartQuantity,
} from '@/lib/cart/cart.server';
import { isProductId, productIdPath } from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';

/**
 * Changes to the cart. They are Server Actions because the token of a signed-in shopper stays
 * on the server. Only the product and the quantity are accepted: the API sets every price.
 */
export type CartResult =
  | { ok: true; cart: Cart }
  | {
      ok: false;
      message: string;
      /** Set when signing in again solves it. */
      signInHref?: string;
    };

export async function addToCartAction(productId: string, quantity: number): Promise<CartResult> {
  return change(productId, quantity, () => addToCart(productId, quantity));
}

export async function setQuantityAction(productId: string, quantity: number): Promise<CartResult> {
  return change(productId, quantity, () => setCartQuantity(productId, quantity));
}

export async function removeItemAction(productId: string): Promise<CartResult> {
  return change(productId, 1, () => removeFromCart(productId));
}

/** The arguments come from the browser, so their types are not to be trusted either. */
async function change(productId: string, quantity: number, apply: () => Promise<void>): Promise<CartResult> {
  const { t } = await getI18n();
  if (typeof productId !== 'string' || !isProductId(productId)) return { ok: false, message: t.errors.outdatedForm };
  if (!isValidQuantity(quantity)) return { ok: false, message: t.product.minimumQuantity };

  try {
    await apply();
    const cart = await readCart();
    revalidatePath('/basket');
    return { ok: true, cart };
  } catch (cause) {
    if (cause instanceof CartFullError) return { ok: false, message: t.basket.tooMany };

    const signedOut = cause instanceof ApiError && cause.status === 401;
    return {
      ok: false,
      message: actionErrorMessage(cause, t, { 404: t.product.notForSale }),
      signInHref: signedOut ? `/login?returnTo=${encodeURIComponent(productIdPath(productId))}` : undefined,
    };
  }
}
