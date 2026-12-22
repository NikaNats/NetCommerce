import Link from 'next/link';
import type { Route } from 'next';

import { ArrowIcon } from '@/components/icons';
import type { PaginationMetadata } from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';

/** Previous/next links. Renders nothing when everything fits on one page. */
export async function Pager({
  pagination,
  hrefFor,
  label,
}: {
  pagination: PaginationMetadata;
  hrefFor: (page: number) => string;
  label: string;
}) {
  if (pagination.totalPages <= 1) return null;
  const { t } = await getI18n();

  return (
    <nav className="pager" aria-label={label}>
      {pagination.hasPreviousPage ? (
        <Link className="btn btn--ghost" href={hrefFor(pagination.page - 1) as Route}>
          {t.common.previous}
        </Link>
      ) : (
        <span className="btn btn--ghost is-disabled" aria-disabled="true">
          {t.common.previous}
        </span>
      )}

      {pagination.hasNextPage ? (
        <Link className="btn btn--ghost" href={hrefFor(pagination.page + 1) as Route}>
          {t.common.next} <ArrowIcon />
        </Link>
      ) : (
        <span className="btn btn--ghost is-disabled" aria-disabled="true">
          {t.common.next}
        </span>
      )}
    </nav>
  );
}
