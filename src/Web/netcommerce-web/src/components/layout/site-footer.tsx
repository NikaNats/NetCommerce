import Link from 'next/link';
import type { Route } from 'next';
import type { ReactNode } from 'react';

import { Logo } from '@/components/layout/logo';
import { LANGUAGE_NAMES } from '@/components/layout/site-header';
import { AccountLink } from '@/components/sign-in-link';
import { categoryHref, type Category } from '@/lib/catalog/categories';
import type { I18n } from '@/lib/i18n';
import { setLocaleAction } from '@/lib/i18n/actions';
import { LOCALES } from '@/lib/i18n/locale';
import type { Shop } from '@/lib/shop/details';
import { setThemeAction } from '@/lib/theme/actions';
import { THEMES, type Theme } from '@/lib/theme/theme';

export function SiteFooter({
  i18n: { t, locale },
  categories,
  signedIn,
  shop,
  theme,
}: {
  i18n: I18n;
  categories: readonly Category[];
  signedIn: boolean;
  shop: Shop | null;
  theme: Theme;
}) {
  const seller = shop?.seller;
  return (
    <footer className="border-t border-line bg-subtle">
      <div className="container-page grid gap-10 py-12 md:py-16 lg:grid-cols-[1.4fr_1fr_1fr_1fr_1.2fr]">
        <div>
          <Logo />
          <p className="mt-3 max-w-[34ch] text-secondary text-fg-2">{t.meta.description}</p>
        </div>

        <div className="grid grid-cols-2 gap-x-6 gap-y-10 md:grid-cols-4 lg:contents">
          <Column title={t.footer.shop}>
            <FooterLink href="/catalog">{t.nav.catalog}</FooterLink>
            <FooterLink href="/catalog?sort=newest">{t.nav.newIn}</FooterLink>
            {categories.slice(0, 5).map((category) => (
              <FooterLink key={category.id} href={categoryHref(category)}>
                {category.name}
              </FooterLink>
            ))}
          </Column>
          <Column title={t.footer.help}>
            <FooterLink href="/legal/returns">{t.nav.returns}</FooterLink>
            <FooterLink href="/legal/terms">{t.nav.terms}</FooterLink>
            <FooterLink href="/legal/privacy">{t.nav.privacy}</FooterLink>
          </Column>
          <Column title={t.footer.account}>
            <li>
              <AccountLink className={LINK} signedIn={signedIn}>
                {signedIn ? t.nav.orders : t.common.signIn}
              </AccountLink>
            </li>
            <FooterLink href="/wishlist">{t.wishlist.title}</FooterLink>
            <FooterLink href="/compare">{t.compare.title}</FooterLink>
            <FooterLink href="/basket">{t.nav.basket}</FooterLink>
          </Column>
          {seller?.email || seller?.phone ? (
            <Column title={t.footer.contact}>
              {seller.phone ? (
                <li>
                  <a className={LINK} href={`tel:${seller.phone.replace(/[^\d+]/g, '')}`}>
                    {seller.phone}
                  </a>
                </li>
              ) : null}
              {seller.email ? (
                <li>
                  <a className={`${LINK} break-all`} href={`mailto:${seller.email}`}>
                    {seller.email}
                  </a>
                </li>
              ) : null}
              {seller.address ? <li className="py-1 text-secondary text-fg-2">{seller.address}</li> : null}
            </Column>
          ) : null}
        </div>
      </div>

      <div className="container-page flex flex-wrap items-center justify-between gap-x-8 gap-y-4 border-t border-line-2 py-6">
        <p className="text-caption text-fg-3">
          {seller?.legalName ? `© ${new Date().getFullYear()} ${seller.legalName}` : 'NetCommerce'}
        </p>
        <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
          <Choice
            label={t.nav.language}
            name="locale"
            action={setLocaleAction}
            selected={locale}
            options={LOCALES.map((value) => ({ value, label: LANGUAGE_NAMES[value], lang: value }))}
          />
          <Choice
            label={t.footer.theme}
            name="theme"
            action={setThemeAction}
            selected={theme}
            options={THEMES.map((value) => ({ value, label: t.footer[value] }))}
          />
        </div>
      </div>
    </footer>
  );
}

const LINK = 'inline-block py-1 text-secondary text-fg-2 transition-colors hover:text-fg hover:underline underline-offset-4';

function Column({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <h2 className="mb-2 text-sm font-semibold">{title}</h2>
      <ul>{children}</ul>
    </div>
  );
}

function FooterLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <li>
      <Link className={LINK} href={href as Route} prefetch={false}>
        {children}
      </Link>
    </li>
  );
}

/** One button per option. They submit a form, so they also work without JavaScript. */
function Choice({
  label,
  name,
  action,
  selected,
  options,
}: {
  label: string;
  name: string;
  action: (form: FormData) => Promise<void>;
  selected: string;
  options: { value: string; label: string; lang?: string }[];
}) {
  return (
    <form action={action}>
      <div role="group" aria-label={label} className="flex flex-wrap rounded-md bg-muted p-0.5">
      {options.map((option) => (
        <button
          key={option.value}
          type="submit"
          name={name}
          value={option.value}
          lang={option.lang}
          aria-pressed={option.value === selected}
          className="min-h-9 rounded-sm px-3 text-[0.8125rem] text-fg-2 transition-colors hover:text-fg aria-pressed:bg-bg aria-pressed:text-fg aria-pressed:shadow-xs"
        >
          {option.label}
        </button>
      ))}
      </div>
    </form>
  );
}
