import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { ApiError, fetchSessionInfo } from '@/lib/api/client.server';
import { getBasket } from '@/lib/api/catalog.server';
import { newIdempotencyKey } from '@/lib/api/headers';
import { requireSession } from '@/lib/auth/guards';
import { canCheckout } from '@/lib/basket/basket';
import { countryOptions } from '@/lib/orders/countries';
import { getShop } from '@/lib/shop/shop.server';
import { CheckoutForm } from '@/app/checkout/checkout-form';
import { ArrowIcon } from '@/components/icons';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.checkout.title, description: t.meta.checkout };
}

export const dynamic = 'force-dynamic';

/**
 * Checkout.
 *
 * Requires a session: POST /api/v1/orders is CustomerOnly, and an anonymous
 * visitor must be sent to login instead of filling an order form that cannot
 * submit. The basket is re-read here for display AND again inside the action
 * for the actual order — the action's copy is authoritative, this one is paint.
 */
export default async function CheckoutPage() {
  await requireSession('/checkout');
  const { locale, t } = await getI18n();

  let basket = null;
  let unavailable = false;
  let forbidden = false;

  try {
    basket = await getBasket();
  } catch (cause) {
    if (cause instanceof ApiError && cause.status === 401) {
      forbidden = true;
    } else {
      console.error('[checkout] basket could not be read', cause);
      unavailable = true;
    }
  }

  const shop = await getShop();
  if (!shop) unavailable = true;

  // Contact prefill from the backend's own introspection — never a locally
  // decoded token. Missing fields degrade to empty inputs, not a failure.
  const sessionInfo = await fetchSessionInfo().catch(() => null);

  // One logical order, one key: minted per page load so a retry of the same
  // submission reuses it (no duplicate order) while a fresh visit starts clean.
  const idempotencyKey = newIdempotencyKey();

  const lines = basket?.items.filter((item) => item.quantity > 0) ?? [];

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

  return (
    <main id="main" className="stack rail">
      <header className="stack" style={{ gap: '0.5rem' }}>
        <h1 className="heading-major">{t.checkout.title}</h1>
      </header>

      {forbidden ? (
        <section className="notice" role="status">
          <strong>{t.common.sessionExpired}</strong>
          <p style={{ margin: '0 0 1rem' }}>
            {t.checkout.signInAgain}
          </p>
          <Link className="btn" href={'/login?returnTo=%2Fcheckout' as Route}>
            {t.common.signIn} <ArrowIcon />
          </Link>
        </section>
      ) : null}

      {unavailable ? (
        <section className="notice" role="status">
          <strong>{t.checkout.unavailable}</strong>
          <p style={{ margin: 0 }}>
            {t.checkout.unavailableBody}
          </p>
        </section>
      ) : null}

      {basket && !canCheckout(basket) ? (
        <section className="panel stack">
          <h2 className="heading-minor">{t.checkout.nothing}</h2>
          <p style={{ margin: 0 }}>{t.checkout.emptyBasket}</p>
          <div>
            <Link className="btn" href={'/catalog' as Route}>
              {t.common.browseCatalog} <ArrowIcon />
            </Link>
          </div>
        </section>
      ) : null}

      {shop && basket && canCheckout(basket) ? (
        <CheckoutForm
          lines={lines.map((item) => ({
            productId: item.productId,
            productName: item.productName,
            quantity: item.quantity,
            price: item.price,
            currency: item.currency ?? null,
          }))}
          totalPrice={basket.totalPrice}
          currency={basket.currency ?? null}
          defaults={{
            customerName: sessionInfo?.username ?? '',
            customerEmail: sessionInfo?.email ?? '',
            idempotencyKey,
          }}
          deliveryCountries={countryOptions(locale, shop.deliveryCountries)}
          billingCountries={countryOptions(locale)}
          stripePublishableKey={stripePublishableKey}
        />
      ) : null}
    </main>
  );
}
