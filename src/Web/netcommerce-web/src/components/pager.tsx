import Link from 'next/link';
import type { Route } from 'next';

import { ArrowIcon } from '@/components/icons';
import type { PaginationMetadata } from '@/lib/catalog/products';

/** Previous/next links. Renders nothing when everything fits on one page. */
export function Pager({
  pagination,
  hrefFor,
  label,
}: {
  pagination: PaginationMetadata;
  hrefFor: (page: number) => string;
  label: string;
}) {
  if (pagination.totalPages <= 1) return null;

  return (
    <nav className="pager" aria-label={label}>
      {pagination.hasPreviousPage ? (
        <Link className="btn btn--ghost" href={hrefFor(pagination.page - 1) as Route}>
          Previous
        </Link>
      ) : (
        <span className="btn btn--ghost is-disabled" aria-disabled="true">
          Previous
        </span>
      )}

      {pagination.hasNextPage ? (
        <Link className="btn btn--ghost" href={hrefFor(pagination.page + 1) as Route}>
          Next <ArrowIcon />
        </Link>
      ) : (
        <span className="btn btn--ghost is-disabled" aria-disabled="true">
          Next
        </span>
      )}
    </nav>
  );
}
