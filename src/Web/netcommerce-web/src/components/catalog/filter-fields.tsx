import Link from 'next/link';
import type { Route } from 'next';
import { clsx } from 'clsx';

import type { CatalogFilters } from '@/lib/catalog/filters';
import type { I18n } from '@/lib/i18n';

export interface CategoryLink {
  name: string;
  href: string;
  current: boolean;
}

/** Shared by the sidebar and the sheet on a phone. */
export function CategoryLinks({
  title,
  links,
  onNavigate,
}: {
  title: string;
  links: readonly CategoryLink[];
  onNavigate?: () => void;
}) {
  return (
    <nav aria-label={title}>
      <h2 className="mb-2 text-sm font-semibold">{title}</h2>
      <ul className="-mx-2">
        {links.map(({ name, href, current }) => (
          <li key={href}>
            <Link
              href={href as Route}
              onClick={onNavigate}
              aria-current={current ? 'page' : undefined}
              className={clsx(
                'flex min-h-11 items-center rounded-sm px-2 text-[0.9375rem] transition-colors lg:min-h-9 lg:text-sm',
                current ? 'bg-muted font-medium text-fg' : 'text-fg-2 hover:bg-hover hover:text-fg',
              )}
            >
              {name}
            </Link>
          </li>
        ))}
      </ul>
    </nav>
  );
}

export function PriceFields({
  filters,
  t,
  currency,
}: {
  filters: Pick<CatalogFilters, 'minPrice' | 'maxPrice'>;
  t: I18n['t'];
  currency: string;
}) {
  const fields = [
    { name: 'min', label: t.catalog.priceFrom, hint: t.catalog.from, value: filters.minPrice },
    { name: 'max', label: t.catalog.priceTo, hint: t.catalog.to, value: filters.maxPrice },
  ];
  return (
    <fieldset>
      <legend className="mb-2 text-sm font-semibold">
        {t.catalog.price}, {currency}
      </legend>
      <div className="grid grid-cols-2 gap-2">
        {fields.map(({ name, label, hint, value }) => (
          <input
            key={name}
            className="input"
            name={name}
            inputMode="decimal"
            autoComplete="off"
            maxLength={9}
            aria-label={label}
            placeholder={hint}
            defaultValue={value}
          />
        ))}
      </div>
    </fieldset>
  );
}
