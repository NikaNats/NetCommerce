import type { ReactNode } from 'react';
import { getI18n } from '@/lib/i18n/server';

/** GET search, so a filtered list can be bookmarked and works without JavaScript. */
export async function SearchForm({
  action,
  search,
  placeholder,
  children,
}: {
  action: string;
  search?: string;
  placeholder: string;
  children?: ReactNode;
}) {
  const { t } = await getI18n();

  return (
    <form className="searchbar" method="get" action={action} role="search">
      <label className="field-label" htmlFor="admin-search">
        {t.common.search}
      </label>
      <input
        id="admin-search"
        className="searchbar__input"
        type="search"
        name="q"
        defaultValue={search ?? ''}
        placeholder={placeholder}
      />
      {children}
      <button className="btn" type="submit">
        {t.common.search}
      </button>
    </form>
  );
}
