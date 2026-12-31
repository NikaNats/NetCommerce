import type { StockState } from '@/lib/inventory/stock';

/** Why a line needs the shopper's attention before ordering. */
export type CartIssue = 'price-changed' | 'not-enough' | 'sold-out' | 'gone';

export interface CartLine {
  productId: string;
  name: string;
  sku: string | null;
  /** The price the line is charged at. */
  price: number;
  currency: string | null;
  quantity: number;
  imageUrl: string | null;
  href: string;
  stock: StockState;
  /** Null when unknown. */
  available: number | null;
  issue: CartIssue | null;
  /** With `price-changed`: what the product costs now. */
  currentPrice: number | null;
}

export interface Cart {
  lines: CartLine[];
  /** Units, not lines: the number on the cart button. */
  count: number;
  subtotal: number;
  /** Null when the lines have different currencies. */
  currency: string | null;
  signedIn: boolean;
}

/** One product in a visitor's cart that has no account behind it yet. */
export interface GuestLine {
  productId: string;
  quantity: number;
  /** The price when it was added. Only used to tell the shopper that it changed. */
  price: number;
}

/** The issues that make an order fail. A changed price is refused by the API too. */
export function blocksOrder(cart: Cart): boolean {
  return cart.lines.some((line) => line.issue !== null);
}
