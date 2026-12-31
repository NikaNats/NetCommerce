import { ChevronDown, Languages, User } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';

import { CartButton } from '@/components/cart/cart-button';
import { DetailsMenu } from '@/components/layout/details-menu';
import { Logo } from '@/components/layout/logo';
import { MobileMenu, type MenuCategory } from '@/components/layout/mobile-menu';
import { WishlistLink } from '@/components/layout/wishlist-link';
import { SearchButton } from '@/components/search/search-button';
import { AccountLink } from '@/components/sign-in-link';
import { iconButton } from '@/components/ui/button';
import { categoryHref, type Category } from '@/lib/catalog/categories';
import type { I18n } from '@/lib/i18n';
import { setLocaleAction } from '@/lib/i18n/actions';
import type { Locale } from '@/lib/i18n/locale';

export const LANGUAGE_NAMES: Record<Locale, string> = { ka: 'ქართული', en: 'English' };

/** Only what the menus in the browser need. */
export function menuCategories(categories: readonly Category[]): MenuCategory[] {
  return categories.map((category) => ({ id: category.id, name: category.name, href: categoryHref(category) }));
}

export function SiteHeader({
  i18n: { t, locale },
  categories,
  signedIn,
}: {
  i18n: I18n;
  categories: readonly Category[];
  signedIn: boolean;
}) {
  const other: Locale = locale === 'ka' ? 'en' : 'ka';
  const navLink = 'flex h-10 items-center rounded-md px-3 text-sm font-medium transition-colors hover:bg-hover';

  return (
    <header className="sticky top-0 z-40 border-b border-line bg-bg">
      <div className="container-page flex h-16 items-center gap-2 lg:gap-6">
        <div className="-ml-2.5 lg:hidden">
          <MobileMenu signedIn={signedIn} categories={menuCategories(categories)} />
        </div>

        <Link href="/" aria-label={t.nav.home} className="rounded-sm">
          <Logo />
        </Link>

        <nav aria-label={t.nav.primary} className="hidden flex-1 items-center gap-1 lg:flex">
          <Link className={navLink} href="/catalog">
            {t.nav.catalog}
          </Link>
          <Link className={navLink} href={'/catalog?sort=newest' as Route}>
            {t.nav.newIn}
          </Link>
          {categories.length > 0 ? (
            <DetailsMenu
              summary={
                <>
                  {t.nav.categories}
                  <ChevronDown size={16} strokeWidth={1.75} aria-hidden="true" />
                </>
              }
              summaryClassName={`${navLink} gap-1`}
            >
              <ul className="absolute top-full left-0 mt-1.5 grid w-64 animate-pop-in rounded-lg bg-raised p-1.5 shadow-sm ring-1 ring-line-2">
                {categories.map((category) => (
                  <li key={category.id}>
                    <Link
                      href={categoryHref(category) as Route}
                      className="block rounded-md px-3 py-2 text-sm transition-colors hover:bg-hover"
                    >
                      {category.name}
                    </Link>
                  </li>
                ))}
              </ul>
            </DetailsMenu>
          ) : null}
        </nav>

        <div className="-mr-2.5 ml-auto flex items-center lg:gap-1">
          <SearchButton />
          {/* A form, so that it also works without JavaScript. */}
          <form action={setLocaleAction} className="hidden lg:block">
            <input type="hidden" name="locale" value={other} />
            <button type="submit" className={`${navLink} gap-2`} lang={other}>
              <Languages size={20} strokeWidth={1.75} aria-hidden="true" />
              <span className="sr-only">{LANGUAGE_NAMES[other]}</span>
              <span aria-hidden="true">{other === 'ka' ? 'ქარ' : 'EN'}</span>
            </button>
          </form>
          <WishlistLink className="max-md:hidden" />
          <AccountLink
            signedIn={signedIn}
            aria-label={signedIn ? t.nav.account : t.common.signIn}
            className={iconButton({ className: 'max-md:hidden' })}
          >
            <User size={20} strokeWidth={1.75} aria-hidden="true" />
          </AccountLink>
          <CartButton />
        </div>
      </div>
    </header>
  );
}
