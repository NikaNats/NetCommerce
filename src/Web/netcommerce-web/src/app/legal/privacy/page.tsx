import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { shopDetails } from '@/lib/shop/details';

export const metadata: Metadata = { title: 'Privacy' };
export const dynamic = 'force-dynamic'; // seller details are set per environment

export default function PrivacyPage() {
  const shop = shopDetails();

  return (
    <LegalPage title="Privacy" shop={shop}>
      <h2>What we keep</h2>
      <p>
        Your name, email, phone number, delivery address and orders. We use them to deliver your
        orders, answer you and meet accounting duties.
      </p>
      <h2>Who else receives it</h2>
      <p>
        The courier receives your name, address and phone number. Stripe processes the payment. Our
        email provider delivers order emails. We do not sell your data.
      </p>
      <h2>Cookies</h2>
      <p>
        We set only the cookies that keep you signed in. Stripe sets its own on the checkout page to
        prevent fraud.
      </p>
      <h2>Your rights</h2>
      <p>
        Write to {shop.email} to see, correct or delete your data. We keep only what the law obliges
        us to keep, such as accounting records.
      </p>
    </LegalPage>
  );
}
