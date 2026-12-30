'use client';

import { Menu } from 'lucide-react';
import dynamic from 'next/dynamic';
import { usePathname } from 'next/navigation';
import { useEffect, useState } from 'react';

import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

export interface MenuCategory {
  id: string;
  name: string;
  href: string;
}

/** Loaded when it is first opened. */
const MobileMenuPanel = dynamic(
  () => import('@/components/layout/mobile-menu-panel').then((file) => file.MobileMenuPanel),
  { ssr: false },
);

export function MobileMenu(props: { categories: readonly MenuCategory[]; signedIn: boolean }) {
  const { t } = useI18n();
  const [open, setOpen] = useState(false);
  const [wasOpened, setWasOpened] = useState(false);
  const pathname = usePathname();
  useEffect(() => setOpen(false), [pathname]);

  return (
    <>
      <button
        type="button"
        className={iconButton()}
        aria-label={t.nav.menu}
        aria-haspopup="dialog"
        onClick={() => {
          setWasOpened(true);
          setOpen(true);
        }}
      >
        <Menu size={22} strokeWidth={1.75} aria-hidden="true" />
      </button>
      {wasOpened ? <MobileMenuPanel {...props} open={open} onOpenChange={setOpen} /> : null}
    </>
  );
}
