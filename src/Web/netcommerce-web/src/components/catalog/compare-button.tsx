'use client';

import { Check, Scale } from 'lucide-react';

import { button } from '@/components/ui/button';
import { useToast } from '@/components/ui/toast';
import { comparison, useRemembered } from '@/lib/client/remembered';
import { useI18n } from '@/lib/i18n/client';

export function CompareButton({ productId, className }: { productId: string; className?: string }) {
  const { t } = useI18n();
  const toast = useToast();
  const ids = useRemembered(comparison) ?? [];
  const added = ids.includes(productId);
  const open = { label: t.compare.open, href: '/compare' };

  const toggle = () => {
    if (added) return comparison.remove(productId);
    if (ids.length >= comparison.limit) return toast({ message: t.compare.full, action: open });
    comparison.add(productId);
    toast({ message: t.compare.added, action: open });
  };

  return (
    <button type="button" aria-pressed={added} onClick={toggle} className={button({ variant: 'ghost', className })}>
      {added ? (
        <Check size={20} strokeWidth={1.75} aria-hidden="true" />
      ) : (
        <Scale size={20} strokeWidth={1.75} aria-hidden="true" />
      )}
      {added ? t.compare.added : t.compare.add}
    </button>
  );
}
