import type { Metadata } from 'next';
import Link from 'next/link';

import { CheckoutForm } from '@/app/checkout/checkout-form';
import { EmptyCartDrawing } from '@/components/illustrations';
import { SignInLink } from '@/components/sign-in-link';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { ApiError, fetchSessionInfo } from '@/lib/api/client.server';
import { newIdempotencyKey } from '@/lib/api/headers';
import { requireSession } from '@/lib/auth/guards';
import { blocksOrder } from '@/lib/cart/cart';
import { readCart } from '@/lib/cart/cart.server';
import { getI18n } from '@/lib/i18n/server';
import { countryOptions } from '@/lib/orders/countries';
import { getShop } from '@/lib/shop/shop.server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.checkout.title, description: t.meta.checkout, robots: { index: false } };
}

export const dynamic = 'force-dynamic';

/**
 * Requires a session: POST /api/v1/orders is CustomerOnly, and an anonymous visitor must be
 * sent to sign in instead of filling a form that cannot be submitted. The basket is read here
 * for display and again inside the action for the order; the action's copy is the one that counts.
 */
export default async function CheckoutPage() {
  await requireSession('/checkout');
  const { locale, t } = await getI18n();

  const [cart, shop, account] = await Promise.all([
    readCart().catch((cause: unknown): 'signed-out' | null => {
      if (cause instanceof ApiError && cause.status === 401) return 'signed-out';
      console.error('[checkout] basket could not be read', cause);
      return null;
    }),
    getShop(),
    // Contact details from the backend's own introspection, never a locally decoded token.
    fetchSessionInfo().catch(() => null),
  ]);

  // Read at request time (this page is force-dynamic), so one image serves any
  // environment. A publishable key is public by design; the secret key stays
  // with the API.
  const stripePublishableKey =
    process.env.STRIPE_PUBLISHABLE_KEY?.trim() ||
    process.env.NEXT_PUBLIC_STRIPE_PUBLISHABLE_KEY?.trim() ||
    null;
  if (!stripePublishableKey) {
    console.error('[checkout] STRIPE_PUBLISHABLE_KEY is not set, so the shop cannot take orders');
  }

  if (cart !== null && cart !== 'signed-out' && cart.lines.length === 0) {
    return (
      <main id="main" className="container-page page">
        <EmptyState
          heading="h1"
          illustration={<EmptyCartDrawing />}
          title={t.checkout.nothing}
          actions={
            <Link className={button()} href="/catalog">
              {t.common.browseCatalog}
            </Link>
          }
        >
          {t.checkout.emptyBasket}
        </EmptyState>
      </main>
    );
  }

  return (
    <main id="main" className="container-page container-checkout page">
      <h1>{t.checkout.title}</h1>
      <div className="mt-8">
        {cart === 'signed-out' ? (
          <div className="stack max-w-xl">
            <p className="notice" role="status">
              <strong>{t.common.sessionExpired}</strong>
              {t.checkout.signInAgain}
            </p>
            <div>
              <SignInLink className={button()} returnTo="/checkout">
                {t.common.signIn}
              </SignInLink>
            </div>
          </div>
        ) : !cart || !shop ? (
          <p className="notice max-w-xl" role="alert">
            <strong>{t.checkout.unavailable}</strong>
            {t.checkout.unavailableBody}
          </p>
        ) : blocksOrder(cart) ? (
          // The API would refuse the order; the basket page says which item and offers the fix.
          <div className="stack max-w-xl">
            <p className="notice" data-tone="warning" role="status">
              {t.basket.fixFirst}
            </p>
            <div>
              <Link className={button()} href="/basket">
                {t.basket.view}
              </Link>
            </div>
          </div>
        ) : (
          <CheckoutForm
            cart={cart}
            defaults={{
              customerName: account?.name ?? '',
              customerEmail: account?.email ?? '',
              // One logical order, one key: made per page load, so that trying the same
              // submission again reuses it and cannot create a second order.
              idempotencyKey: newIdempotencyKey(),
            }}
            deliveryCountries={countryOptions(locale, shop.deliveryCountries)}
            billingCountries={countryOptions(locale)}
            stripePublishableKey={stripePublishableKey}
          />
        )}
      </div>
    </main>
  );
}
