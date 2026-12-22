import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { shopDetails } from '@/lib/shop/details';

export const metadata: Metadata = { title: 'Terms of sale' };
export const dynamic = 'force-dynamic'; // seller details are set per environment

export default function TermsPage() {
  const shop = shopDetails();

  return (
    <LegalPage title="Terms of sale" shop={shop}>
      <h2>Seller</h2>
      <p>You buy from {shop.legalName}. These terms apply to every order placed in this shop.</p>
      <h2>Prices and payment</h2>
      <p>
        The checkout shows the full price, including delivery, before you place the order. You pay
        by card. Stripe processes the payment and we never see your card number. The card is
        charged a few minutes after you place the order.
      </p>
      <h2>Changing your mind before delivery</h2>
      <p>
        You can cancel on the order page until the order is shipped. If the card has already been
        charged, we refund the full amount.
      </p>
      <h2>Delivery</h2>
      <p>
        We deliver to the address you enter, within 30 calendar days of the order at the latest.
        When the order is shipped, its page shows the courier and the tracking number.
      </p>
      <h2>Returns</h2>
      <p>
        You may return goods within 14 calendar days. See <a href="/legal/returns">Returns and refunds</a>.
      </p>
    </LegalPage>
  );
}
