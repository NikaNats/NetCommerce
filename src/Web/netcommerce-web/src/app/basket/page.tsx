import type { Metadata } from 'next';

import { CartPage } from '@/components/cart/cart-page';
import { SignInLink } from '@/components/sign-in-link';
import { button } from '@/components/ui/button';
import { ApiError } from '@/lib/api/client.server';
import type { Cart } from '@/lib/cart/cart';
import { readCart } from '@/lib/cart/cart.server';
import { getI18n } from '@/lib/i18n/server';
import { countryNamer } from '@/lib/orders/countries';
import { getShop } from '@/lib/shop/shop.server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.basket.title, robots: { index: false } };
}

export const dynamic = 'force-dynamic';

/** The cart, with or without an account. Ordering needs the account; collecting does not. */
export default async function BasketPage() {
  const { locale, t } = await getI18n();
  const [result, shop] = await Promise.all([
    readCart().catch((cause: unknown): Cart | 'signed-out' | 'unavailable' => {
      // The session existed but the API refused its token: the shopper signs in again.
      if (cause instanceof ApiError && cause.status === 401) return 'signed-out';
      console.error('[basket] basket could not be read', cause);
      return 'unavailable';
    }),
    getShop(),
  ]);

  return (
    <main id="main" className="container-page container-checkout page">
      {result === 'signed-out' ? (
        <section className="stack max-w-xl">
          <h1>{t.basket.title}</h1>
          <div className="notice" role="status">
            <strong>{t.common.sessionExpired}</strong>
            {t.basket.signInAgain}
          </div>
          <div>
            <SignInLink className={button()} returnTo="/basket">
              {t.common.signIn}
            </SignInLink>
          </div>
        </section>
      ) : result === 'unavailable' ? (
        <section className="stack max-w-xl">
          <h1>{t.basket.title}</h1>
          <div className="notice" role="alert">
            <strong>{t.basket.unavailable}</strong>
            {t.basket.unavailableBody}
          </div>
        </section>
      ) : (
        <CartPage
          initial={result}
          deliveryNote={
            shop
              ? [
                  t.basket.deliversTo(shop.deliveryCountries.map(countryNamer(locale)).join(', ')),
                  shop.vatRegistered ? t.common.vatIncluded : '',
                ].join(' ')
              : null
          }
        />
      )}
    </main>
  );
}
