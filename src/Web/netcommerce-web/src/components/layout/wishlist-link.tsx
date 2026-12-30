'use client';

import { Heart } from 'lucide-react';
import Link from 'next/link';

import { iconButton } from '@/components/ui/button';
import { useRemembered, wishlist } from '@/lib/client/remembered';
import { useI18n } from '@/lib/i18n/client';

export function WishlistLink({ className }: { className?: string }) {
  const { t } = useI18n();
  const count = useRemembered(wishlist)?.length ?? 0;

  return (
    <Link href="/wishlist" aria-label={t.wishlist.title} className={iconButton({ className: `relative ${className}` })}>
      <Heart size={20} strokeWidth={1.75} aria-hidden="true" />
      {count > 0 ? <span aria-hidden="true" className="absolute top-2 right-2 size-2 rounded-full bg-primary" /> : null}
    </Link>
  );
}
