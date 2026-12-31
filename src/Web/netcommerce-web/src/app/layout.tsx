import type { Metadata, Viewport } from 'next';
import Link from 'next/link';
import { cookies } from 'next/headers';

import { CartDrawer } from '@/components/cart/cart-drawer';
import { CartProvider } from '@/components/cart/cart-provider';
import { BottomNav } from '@/components/layout/bottom-nav';
import { SiteFooter } from '@/components/layout/site-footer';
import { menuCategories, SiteHeader } from '@/components/layout/site-header';
import { SearchProvider } from '@/components/search/search-provider';
import { ToastProvider } from '@/components/ui/toast';
import { getCategories } from '@/lib/api/catalog.server';
import { getSession } from '@/lib/auth/server-session';
import { topCategories } from '@/lib/catalog/categories';
import { siteOrigin } from '@/lib/config';
import { LocaleProvider } from '@/lib/i18n/client';
import { getI18n } from '@/lib/i18n/server';
import { getShop } from '@/lib/shop/shop.server';
import { normalizeTheme, THEME_COOKIE } from '@/lib/theme/theme';
import { fontVariablesClassName } from './fonts';
import './globals.css';

export async function generateMetadata(): Promise<Metadata> {
  const { t, locale } = await getI18n();
  return {
    // metadataBase makes every relative OG/canonical URL absolute. Without it
    // social unfurlers and indexers receive relative paths, which they discard.
    metadataBase: new URL(siteOrigin()),
    title: {
      default: 'NetCommerce',
      template: '%s · NetCommerce',
    },
    description: t.meta.description,
    openGraph: {
      siteName: 'NetCommerce',
      type: 'website',
      locale: locale === 'ka' ? 'ka_GE' : 'en_US',
    },
  };
}

/** The bar of a phone's browser takes the colour of the page (--bg in globals.css). */
const PAGE_COLORS = { light: '#ffffff', dark: '#191919' };

export async function generateViewport(): Promise<Viewport> {
  const theme = normalizeTheme((await cookies()).get(THEME_COOKIE)?.value);
  return {
    // The bottom menu reaches into the area around the home indicator of a phone.
    viewportFit: 'cover',
    themeColor:
      theme === 'system'
        ? [
            { media: '(prefers-color-scheme: light)', color: PAGE_COLORS.light },
            { media: '(prefers-color-scheme: dark)', color: PAGE_COLORS.dark },
          ]
        : PAGE_COLORS[theme],
  };
}

export default async function RootLayout({ children }: { children: React.ReactNode }) {
  // The frame of the page must render even when the session store or the API is down.
  const [i18n, store, signedIn, allCategories, shop] = await Promise.all([
    getI18n(),
    cookies(),
    getSession().then(Boolean, () => false),
    getCategories().catch(() => []),
    getShop(),
  ]);
  const { locale, t } = i18n;
  const theme = normalizeTheme(store.get(THEME_COOKIE)?.value);
  const categories = topCategories(allCategories);

  return (
    <html lang={locale} data-theme={theme} className={fontVariablesClassName}>
      <body className="flex flex-col">
        {/* Skip link: keyboard users land here first, not in the nav. */}
        <a className="skip-link" href="#main">
          {t.nav.skip}
        </a>

        <LocaleProvider locale={locale}>
          <ToastProvider>
            <CartProvider>
              <SearchProvider categories={menuCategories(categories)}>
                <aside aria-label={t.nav.returns} className="bg-subtle px-4 py-2 text-center text-caption text-fg-2">
                  {t.nav.announcement}.{' '}
                  <Link className="link" href="/legal/returns">
                    {t.nav.announcementLink}
                  </Link>
                </aside>
                <SiteHeader i18n={i18n} categories={categories} signedIn={signedIn} />
                <div className="flex-1">{children}</div>
                <SiteFooter i18n={i18n} categories={categories} signedIn={signedIn} shop={shop} theme={theme} />
                <BottomNav signedIn={signedIn} />
                <CartDrawer />
              </SearchProvider>
            </CartProvider>
          </ToastProvider>
        </LocaleProvider>
      </body>
    </html>
  );
}
