'use client';

import { Heart } from 'lucide-react';

import { button, iconButton } from '@/components/ui/button';
import { useToast } from '@/components/ui/toast';
import { useRemembered, wishlist } from '@/lib/client/remembered';
import { useI18n } from '@/lib/i18n/client';

/** A heart that saves the product in this browser. `labelled` also shows the words. */
export function WishlistButton({
  productId,
  name,
  labelled = false,
  className,
}: {
  productId: string;
  name: string;
  labelled?: boolean;
  className?: string;
}) {
  const { t } = useI18n();
  const toast = useToast();
  const saved = useRemembered(wishlist)?.includes(productId) ?? false;

  const toggle = () => {
    if (saved) {
      wishlist.remove(productId);
      toast({ message: t.wishlist.removed, action: { label: t.common.undo, onClick: () => wishlist.add(productId) } });
    } else {
      wishlist.add(productId);
      toast({ message: t.wishlist.added, action: { label: t.wishlist.title, href: '/wishlist' } });
    }
  };

  return (
    <button
      type="button"
      onClick={toggle}
      aria-pressed={saved}
      aria-label={labelled ? undefined : t.wishlist.add(name)}
      className={labelled ? button({ variant: 'ghost', className }) : iconButton({ className })}
    >
      <Heart
        size={20}
        strokeWidth={1.75}
        fill="currentColor"
        fillOpacity={saved ? 1 : 0}
        className="transition-[fill-opacity] duration-180"
        aria-hidden="true"
      />
      {labelled ? (saved ? t.wishlist.saved : t.wishlist.save) : null}
    </button>
  );
}
