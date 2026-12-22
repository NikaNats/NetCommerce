import type { ReactNode } from 'react';

/** GET search, so a filtered list can be bookmarked and works without JavaScript. */
export function SearchForm({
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
  return (
    <form className="searchbar" method="get" action={action} role="search">
      <label className="field-label" htmlFor="admin-search">
        Search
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
        Search
      </button>
    </form>
  );
}
