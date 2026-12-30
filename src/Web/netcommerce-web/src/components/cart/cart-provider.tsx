'use client';

import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';

import { addToCartAction, removeItemAction, setQuantityAction, type CartResult } from '@/app/basket/actions';
import { useToast } from '@/components/ui/toast';
import type { Cart, CartLine } from '@/lib/cart/cart';
import { wishlist } from '@/lib/client/remembered';
import { useI18n } from '@/lib/i18n/client';

interface CartContextValue {
  /** Null until it is read, or when it could not be read. */
  cart: Cart | null;
  failed: boolean;
  drawerOpen: boolean;
  setDrawerOpen: (open: boolean) => void;
  /** Resolves to whether it worked. The drawer opens, or a message explains the failure. */
  add: (productId: string, quantity: number) => Promise<boolean>;
  setQuantity: (line: CartLine, quantity: number) => void;
  /** Agree to the price the product has now. */
  acceptPrice: (line: CartLine) => void;
  remove: (line: CartLine) => void;
  saveForLater: (line: CartLine) => void;
  /** The last removal, for the open drawer: the keyboard cannot leave it to reach a toast. */
  removed: Removed | null;
}

interface Removed {
  message: string;
  undo: () => void;
}

const CartContext = createContext<CartContextValue | null>(null);

export function useCart(): CartContextValue {
  const value = useContext(CartContext);
  if (!value) throw new Error('useCart needs a CartProvider above it');
  return value;
}

/** Wait for the last of several quick clicks on + or -. */
const QUANTITY_DELAY_MS = 350;

/**
 * The cart, shared by the header, the drawer, the cart page and every buy button. A change is
 * shown at once and then confirmed with the cart the server returns.
 */
export function CartProvider({ children }: { children: ReactNode }) {
  const { t } = useI18n();
  const toast = useToast();
  const [cart, setCart] = useState<Cart | null>(null);
  const [failed, setFailed] = useState(false);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [removed, setRemoved] = useState<Removed | null>(null);
  useEffect(() => setRemoved(null), [drawerOpen]);
  /** Changes run one after another: two at once could overwrite each other. */
  const queue = useRef<Promise<unknown>>(Promise.resolve());
  const waiting = useRef(new Map<string, ReturnType<typeof setTimeout>>());

  const reload = useCallback(async () => {
    try {
      const response = await fetch('/api/bff/cart');
      if (!response.ok) throw new Error(String(response.status));
      setCart((await response.json()) as Cart);
      setFailed(false);
    } catch {
      setCart(null);
      setFailed(true);
    }
  }, []);

  useEffect(() => {
    void reload();
  }, [reload]);

  const run = useCallback(
    (change: () => Promise<CartResult>): Promise<boolean> => {
      const result = queue.current.then(async () => {
        const outcome = await change().catch(
          (): CartResult => ({ ok: false, message: t.errors.unreachable }),
        );
        if (outcome.ok) {
          setCart(outcome.cart);
          setFailed(false);
          return true;
        }
        toast({
          message: outcome.message,
          action: outcome.signInHref ? { label: t.common.signIn, href: outcome.signInHref } : undefined,
        });
        await reload();
        return false;
      });
      queue.current = result;
      return result;
    },
    [reload, t, toast],
  );

  const value = useMemo<CartContextValue>(() => {
    const patch = (lines: (before: CartLine[]) => CartLine[]) =>
      setCart((before) => {
        if (!before) return before;
        const after = lines(before.lines);
        return {
          ...before,
          lines: after,
          count: after.reduce((sum, line) => sum + line.quantity, 0),
          subtotal: after.reduce((sum, line) => sum + Math.round(line.price * 100) * line.quantity, 0) / 100,
        };
      });

    const forget = (productId: string) => {
      clearTimeout(waiting.current.get(productId));
      waiting.current.delete(productId);
    };

    const drop = (line: CartLine, message: string, undo: () => void) => {
      forget(line.productId);
      patch((lines) => lines.filter((other) => other.productId !== line.productId));
      void run(() => removeItemAction(line.productId)).then((ok) => {
        if (!ok) return;
        if (drawerOpen) setRemoved({ message, undo: () => (setRemoved(null), undo()) });
        else toast({ message, action: { label: t.common.undo, onClick: undo } });
      });
    };
    const putBack = (line: CartLine) => void run(() => addToCartAction(line.productId, line.quantity));

    return {
      cart,
      failed,
      drawerOpen,
      setDrawerOpen,
      removed,
      async add(productId, quantity) {
        const ok = await run(() => addToCartAction(productId, quantity));
        if (ok) setDrawerOpen(true);
        return ok;
      },
      setQuantity(line, quantity) {
        patch((lines) => lines.map((other) => (other.productId === line.productId ? { ...other, quantity } : other)));
        forget(line.productId);
        waiting.current.set(
          line.productId,
          setTimeout(() => {
            waiting.current.delete(line.productId);
            void run(() => setQuantityAction(line.productId, quantity));
          }, QUANTITY_DELAY_MS),
        );
      },
      acceptPrice(line) {
        void run(() => setQuantityAction(line.productId, line.quantity));
      },
      remove(line) {
        drop(line, t.basket.removedNamed(line.name), () => putBack(line));
      },
      saveForLater(line) {
        const alreadySaved = wishlist.read().includes(line.productId);
        wishlist.add(line.productId);
        drop(line, t.basket.savedForLater(line.name), () => {
          if (!alreadySaved) wishlist.remove(line.productId);
          putBack(line);
        });
      },
    };
  }, [cart, failed, drawerOpen, removed, run, t, toast]);

  return <CartContext value={value}>{children}</CartContext>;
}
