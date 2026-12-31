import { ChevronLeft, ChevronRight } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';
import { clsx } from 'clsx';

import type { PaginationMetadata } from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';
import { pagesToShow } from '@/lib/navigation/pages';

/** Links to the pages around this one, and to the first and the last. */
export async function Pager({
  pagination: { page, totalPages },
  hrefFor,
  label,
}: {
  pagination: PaginationMetadata;
  hrefFor: (page: number) => string;
  label: string;
}) {
  if (totalPages <= 1) return null;
  const { t } = await getI18n();
  const box = 'flex h-11 min-w-11 items-center justify-center gap-1.5 rounded-md px-2 text-sm tabular-nums';

  const step = (target: number, name: string, icon: React.ReactNode, rel: 'prev' | 'next') =>
    target >= 1 && target <= totalPages ? (
      <Link href={hrefFor(target) as Route} rel={rel} aria-label={name} className={clsx(box, 'hover:bg-hover')}>
        {icon}
      </Link>
    ) : (
      <span aria-hidden="true" className={clsx(box, 'opacity-35')}>
        {icon}
      </span>
    );

  return (
    <nav aria-label={label} className="mt-12 flex items-center justify-center gap-1">
      {step(page - 1, t.common.previous, <ChevronLeft size={18} strokeWidth={1.75} aria-hidden="true" />, 'prev')}
      {pagesToShow(page, totalPages).map((shown, at) =>
        shown === null ? (
          <span key={`gap-${at}`} aria-hidden="true" className="px-1 text-fg-3">
            …
          </span>
        ) : (
          <Link
            key={shown}
            href={hrefFor(shown) as Route}
            aria-label={t.common.page(shown)}
            aria-current={shown === page ? 'page' : undefined}
            className={clsx(box, shown === page ? 'bg-muted font-semibold' : 'text-fg-2 hover:bg-hover')}
          >
            {shown}
          </Link>
        ),
      )}
      {step(page + 1, t.common.next, <ChevronRight size={18} strokeWidth={1.75} aria-hidden="true" />, 'next')}
    </nav>
  );
}
