import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { getBasket } from '@/lib/api/catalog.server';
import { ApiError } from '@/lib/api/client.server';
import { canCheckout, distinctItemCount } from '@/lib/basket/basket';
import { requireSession } from '@/lib/auth/guards';

import { BasketLine } from '@/components/basket/basket-line';
import { ArrowIcon } from '@/components/icons';
import { getI18n } from '@/lib/i18n/server';
import { countryNamer } from '@/lib/orders/countries';
import { getShop } from '@/lib/shop/shop.server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.basket.title };
}

export const dynamic = 'force-dynamic';

/**
 * Basket.
 *
 * Requires a session: the whole /api/v1/basket group is `.RequireAuthorization()`
 * and rate limited per user. requireSession runs before any fetch so an
 * anonymous visitor is sent to login instead of seeing an empty-basket screen
 * that implies "you have nothing" rather than "you are not signed in".
 */
export default async function BasketPage() {
  await requireSession('/basket');
  const { locale, t, money } = await getI18n();
  const shop = await getShop();

  let basket = null;
  let unavailable = false;
  let forbidden = false;

  try {
    basket = await getBasket();
  } catch (cause) {
    if (cause instanceof ApiError && cause.status === 401) {
      // The session existed but the API rejected the token (expired, or the SSO
      // session ended). Sign out cleanly rather than showing a broken basket.
      forbidden = true;
    } else {
      console.error('[basket] basket could not be read', cause);
      unavailable = true;
    }
  }

  const lines = basket?.items.filter((item) => item.quantity > 0) ?? [];
  const count = basket ? distinctItemCount(basket) : 0;

  return (
    <main id="main" className="stack rail">
      <header className="stack" style={{ gap: '0.5rem' }}>
        <h1 className="heading-major">{t.basket.title}</h1>
        {basket ? (
          <p className="figure">
            {t.basket.lines(count)}
          </p>
        ) : null}
      </header>

      {forbidden ? (
        <section className="notice" role="status">
          <strong>{t.common.sessionExpired}</strong>
          <p style={{ margin: '0 0 1rem' }}>
            {t.basket.signInAgain}
          </p>
          <Link className="btn" href={'/login?returnTo=%2Fbasket' as Route}>
            {t.common.signIn} <ArrowIcon />
          </Link>
        </section>
      ) : null}

      {unavailable ? (
        <section className="notice" role="status">
          <strong>{t.basket.unavailable}</strong>
          <p style={{ margin: 0 }}>
            {t.basket.unavailableBody}
          </p>
        </section>
      ) : null}

      {basket && lines.length === 0 ? (
        <section className="panel stack">
          <h2 className="heading-minor">{t.basket.empty}</h2>
          <p style={{ margin: 0 }}>
            {t.basket.emptyBody}
          </p>
          <div>
            <Link className="btn" href={'/catalog' as Route}>
              {t.common.browseCatalog} <ArrowIcon />
            </Link>
          </div>
        </section>
      ) : null}

      {basket && lines.length > 0 ? (
        <>
          <table className="basket">
            <caption className="sr-only">{t.basket.caption}</caption>
            <thead>
              <tr>
                <th scope="col" className="field-label">
                  {t.basket.item}
                </th>
                <th scope="col" className="field-label">
                  {t.basket.unit}
                </th>
                <th scope="col" className="field-label">
                  {t.basket.quantity}
                </th>
                <th scope="col" className="field-label">
                  {t.basket.lineTotal}
                </th>
                <th scope="col" className="field-label">
                  <span className="sr-only">{t.basket.actions}</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {lines.map((item) => (
                <BasketLine key={item.productId} item={item} />
              ))}
            </tbody>
          </table>

          <section className="basket__summary panel stack">
            {/* The server's own total, not a client-side sum. A basket total that
                disagrees with checkout is a financial-integrity bug. */}
            <div className="row" style={{ justifyContent: 'space-between' }}>
              <h2 className="heading-minor" style={{ margin: 0 }}>
                {t.basket.total}
              </h2>
              <p className="basket__total figure" style={{ margin: 0 }}>
                {money(basket.totalPrice, basket.currency)}
              </p>
            </div>

            <p className="field-label" style={{ margin: 0 }}>
              {basket.currency ? t.basket.deliveryNote : t.basket.mixedCurrency}{' '}
              {shop?.vatRegistered ? t.common.vatIncluded : null}{' '}
              {shop
                ? t.basket.deliversTo(shop.deliveryCountries.map(countryNamer(locale)).join(', '))
                : null}
            </p>

            <div className="row">
              <Link className="btn btn--ghost" href={'/catalog' as Route}>
                {t.basket.continue}
              </Link>
              {canCheckout(basket) ? (
                <Link className="btn" href={'/checkout' as Route}>
                  {t.basket.checkout} <ArrowIcon />
                </Link>
              ) : null}
            </div>
          </section>
        </>
      ) : null}
    </main>
  );
}