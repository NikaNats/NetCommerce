import type { ReactNode } from 'react';

import type { ShopDetails } from '@/lib/shop/details';

/** Frame of a legal page: heading, text, and who the seller is. */
export function LegalPage({
  title,
  shop,
  children,
}: {
  title: string;
  shop: ShopDetails;
  children: ReactNode;
}) {
  return (
    <main id="main" className="stack rail prose">
      <h1 className="heading-major">{title}</h1>
      {children}
      <h2>Contact</h2>
      <address>
        {shop.legalName}
        <br />
        {shop.address}
        <br />
        {shop.email}
        <br />
        {shop.phone}
      </address>
    </main>
  );
}
