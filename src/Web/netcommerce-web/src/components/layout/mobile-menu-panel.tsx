'use client';

import { ChevronRight, Languages } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';

import type { MenuCategory } from '@/components/layout/mobile-menu';
import { AccountLink } from '@/components/sign-in-link';
import { Sheet } from '@/components/ui/sheet';
import { setLocaleAction } from '@/lib/i18n/actions';
import { useI18n } from '@/lib/i18n/client';

export function MobileMenuPanel({
  categories,
  signedIn,
  open,
  onOpenChange,
}: {
  categories: readonly MenuCategory[];
  signedIn: boolean;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const { t, locale } = useI18n();

  const other = locale === 'ka' ? 'en' : 'ka';
  const row = 'flex min-h-12 w-full items-center justify-between rounded-md px-3 text-[0.9375rem] font-medium hover:bg-hover';
  const close = () => onOpenChange(false);

  return (
    <Sheet open={open} onOpenChange={onOpenChange} side="left" title={t.nav.menu}>
      <nav aria-label={t.nav.primary} className="-mx-3">
        <Link className={row} href="/catalog" onClick={close}>
          {t.nav.catalog}
        </Link>
        <Link className={row} href={'/catalog?sort=newest' as Route} onClick={close}>
          {t.nav.newIn}
        </Link>
        {categories.length > 0 ? (
          <>
            <h2 className="px-3 pt-5 pb-1 text-caption text-fg-3">{t.nav.categories}</h2>
            <ul>
              {categories.map((category) => (
                <li key={category.id}>
                  <Link className={row} href={category.href as Route} onClick={close}>
                    {category.name}
                    <ChevronRight size={16} strokeWidth={1.75} aria-hidden="true" className="text-fg-3" />
                  </Link>
                </li>
              ))}
            </ul>
          </>
        ) : null}
        <hr className="mx-3 my-4 border-line-2" />
        <Link className={row} href="/wishlist" onClick={close}>
          {t.wishlist.title}
        </Link>
        <Link className={row} href="/compare" onClick={close}>
          {t.compare.title}
        </Link>
        <AccountLink className={row} signedIn={signedIn}>
          {signedIn ? t.nav.orders : t.common.signIn}
        </AccountLink>
        <form action={setLocaleAction}>
          <input type="hidden" name="locale" value={other} />
          <button type="submit" className={row} lang={other}>
            {other === 'ka' ? 'ქართული' : 'English'}
            <Languages size={18} strokeWidth={1.75} aria-hidden="true" className="text-fg-3" />
          </button>
        </form>
      </nav>
    </Sheet>
  );
}
