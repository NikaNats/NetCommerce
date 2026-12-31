'use client';

import dynamic from 'next/dynamic';
import { usePathname } from 'next/navigation';
import { useEffect, useState } from 'react';

import { useCart } from '@/components/cart/cart-provider';

const CartPanel = dynamic(() => import('@/components/cart/cart-panel').then((file) => file.CartPanel), { ssr: false });

/** The cart panel. Its code is loaded when it first opens. */
export function CartDrawer() {
  const { drawerOpen, setDrawerOpen } = useCart();
  const pathname = usePathname();
  // Another page was opened, for example with the back button.
  useEffect(() => setDrawerOpen(false), [pathname, setDrawerOpen]);

  const [wasOpened, setWasOpened] = useState(false);
  useEffect(() => {
    if (drawerOpen) setWasOpened(true);
  }, [drawerOpen]);

  return wasOpened ? <CartPanel /> : null;
}
