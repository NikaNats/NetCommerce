import type { Metadata } from 'next';

import { getSession } from '@/lib/auth/server-session';
import { siteOrigin } from '@/lib/config';
import { setLocaleAction } from '@/lib/i18n/actions';
import { LocaleProvider } from '@/lib/i18n/client';
import type { Locale } from '@/lib/i18n/locale';
import { getI18n } from '@/lib/i18n/server';
import { fontVariablesClassName } from './fonts';
import './globals.css';

const LANGUAGE_NAMES: Record<Locale, string> = { ka: 'ქართული', en: 'English' };

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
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
    },
  };
}

export default async function RootLayout({ children }: { children: React.ReactNode }) {
  const { locale, t } = await getI18n();
  // The menu must render even when the session store is down.
  const signedIn = Boolean(await getSession().catch(() => undefined));
  const other: Locale = locale === 'ka' ? 'en' : 'ka';

  return (
    // fontVariablesClassName publishes the --loaded-* custom properties on <html>
    // so globals.css can reference them.
    //
    // They come from next/font/google, which self-hosts the woff2 files at build
    // time. The previous CSS @import from fonts.googleapis.com was blocked by the
    // Content Security Policy — `style-src 'self' 'unsafe-inline'` and
    // `font-src 'self' data:` allowlisted neither origin — so the whole type system
    // silently fell back to system serif/sans. See src/app/fonts.ts.
    <html lang={locale} className={fontVariablesClassName}>
      <body>
        {/* Skip link: keyboard users land here first, not in the nav. */}
        <a className="skip-link" href="#main">
          {t.nav.skip}
        </a>

        <div className="shell">
          <div className="masthead rail--full">
            <a href="/" aria-label={t.nav.home}>
              <p className="wordmark">
                Net<em>Commerce</em>
              </p>
            </a>
            <nav className="masthead__nav" aria-label={t.nav.primary}>
              <a href="/catalog">{t.nav.catalog}</a>
              <a href="/basket">{t.nav.basket}</a>
              {signedIn ? (
                <a href="/orders">{t.nav.orders}</a>
              ) : (
                <a href="/login?returnTo=%2Forders" rel="nofollow">
                  {t.common.signIn}
                </a>
              )}
              {/* A form, so that it also works without JavaScript. */}
              <form action={setLocaleAction}>
                <input type="hidden" name="locale" value={other} />
                <button className="masthead__language" type="submit" lang={other}>
                  {LANGUAGE_NAMES[other]}
                </button>
              </form>
            </nav>
          </div>

          <LocaleProvider locale={locale}>{children}</LocaleProvider>
        </div>

        <div className="shell">
          <footer className="rail--full" style={{ marginTop: '3rem' }}>
            <nav className="masthead__nav" aria-label={t.nav.legal}>
              <a href="/legal/terms">{t.nav.terms}</a>
              <a href="/legal/returns">{t.nav.returns}</a>
              <a href="/legal/privacy">{t.nav.privacy}</a>
            </nav>
          </footer>
        </div>
      </body>
    </html>
  );
}
