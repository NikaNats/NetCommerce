'use client';

import { Heart, House, LayoutGrid, Search, User } from 'lucide-react';
import Link from 'next/link';
import { AccountLink } from '@/components/sign-in-link';
import { usePathname } from 'next/navigation';

import { useSearch } from '@/components/search/search-provider';
import { useI18n } from '@/lib/i18n/client';

const ITEM =
  'flex h-14 w-full flex-col items-center justify-center gap-0.5 text-[0.6875rem] font-medium text-fg-3 aria-[current=page]:text-fg';

/** The five main places, in reach of a thumb. A product page shows its buy bar here instead. */
export function BottomNav({ signedIn }: { signedIn: boolean }) {
  const { t } = useI18n();
  const pathname = usePathname();
  const { openSearch } = useSearch();
  const icon = { size: 22, strokeWidth: 1.75, 'aria-hidden': true } as const;
  const current = (path: string) =>
    (path === '/' ? pathname === '/' : pathname.startsWith(path)) ? ('page' as const) : undefined;

  if (pathname.startsWith('/checkout') || pathname.startsWith('/admin')) return null;

  return (
    <nav
      aria-label={t.nav.mobile}
      className="fixed inset-x-0 bottom-0 z-30 border-t border-line-2 bg-bg pb-[env(safe-area-inset-bottom)] md:hidden [body:has([data-sticky-buy])_&]:hidden"
    >
      <ul className="grid grid-cols-5">
        <li>
          <Link className={ITEM} href="/" aria-current={current('/')}>
            <House {...icon} />
            {t.nav.homeShort}
          </Link>
        </li>
        <li>
          <Link className={ITEM} href="/catalog" aria-current={current('/catalog')}>
            <LayoutGrid {...icon} />
            {t.nav.catalog}
          </Link>
        </li>
        <li>
          <button type="button" className={ITEM} aria-haspopup="dialog" onClick={openSearch}>
            <Search {...icon} />
            {t.common.search}
          </button>
        </li>
        <li>
          <Link className={ITEM} href="/wishlist" aria-current={current('/wishlist')}>
            <Heart {...icon} />
            {t.wishlist.title}
          </Link>
        </li>
        <li>
          <AccountLink className={ITEM} signedIn={signedIn} aria-current={current('/orders')}>
            <User {...icon} />
            {signedIn ? t.nav.account : t.common.signIn}
          </AccountLink>
        </li>
      </ul>
    </nav>
  );
}
