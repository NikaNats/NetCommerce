import type { ReactNode } from 'react';
import { button } from '@/components/ui/button';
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
    <form className="toolbar" method="get" action={action} role="search">
      <label className="field">
        <span className="field-label">{t.common.search}</span>
        <input type="search" name="q" defaultValue={search ?? ''} placeholder={placeholder} />
      </label>
      {children}
      <button className={button({ size: 'lg' })} type="submit">
        {t.common.search}
      </button>
    </form>
  );
}
