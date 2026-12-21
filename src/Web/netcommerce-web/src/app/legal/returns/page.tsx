import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { shopDetails } from '@/lib/shop/details';

export const metadata: Metadata = { title: 'Returns and refunds' };
export const dynamic = 'force-dynamic'; // seller details are set per environment

/**
 * Follows articles 13 to 15 of the Law of Georgia on the Protection of Consumer Rights:
 * https://matsne.gov.ge/en/document/view/5420598
 */
export default function ReturnsPage() {
  const shop = shopDetails();

  return (
    <LegalPage title="Returns and refunds" shop={shop}>
      <h2>14 days to change your mind</h2>
      <p>
        You may withdraw from the purchase within 14 calendar days of receiving the goods, without
        giving a reason.
      </p>
      <h2>How to return an order</h2>
      <ol>
        <li>
          Write to {shop.email} within the 14 days. Give your name, your address, the order number
          and the dates you ordered and received the goods.
        </li>
        <li>Send the goods back to {shop.address} within 7 calendar days of writing to us.</li>
      </ol>
      <h2>Your refund</h2>
      <p>
        We refund the full amount, including standard delivery, to the card you paid with, within
        14 calendar days of your message. We may wait until the goods or proof of sending arrive.
        You pay for sending the goods back. If the goods lost value because you used them more than
        needed to check them, we may deduct that loss.
      </p>
      <h2>What cannot be returned</h2>
      <p>
        Goods made to your order, goods that spoil quickly, and sealed goods that cannot be
        returned for hygiene or health reasons once opened.
      </p>
      <h2>Faulty goods</h2>
      <p>If the goods are faulty or not what you ordered, write to {shop.email}. The limits above do not apply.</p>
    </LegalPage>
  );
}
