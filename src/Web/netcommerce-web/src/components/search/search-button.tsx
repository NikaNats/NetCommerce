'use client';

import { Search } from 'lucide-react';

import { useSearch } from '@/components/search/search-provider';
import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

/** Opens the search window. Without JavaScript it is a link to the search on the catalog page. */
export function SearchButton() {
  const { t } = useI18n();
  const { openSearch } = useSearch();
  return (
    <a
      href="/catalog"
      aria-label={t.common.search}
      aria-haspopup="dialog"
      aria-keyshortcuts="Control+K Meta+K"
      className={iconButton()}
      onClick={(event) => {
        event.preventDefault();
        openSearch();
      }}
    >
      <Search size={20} strokeWidth={1.75} aria-hidden="true" />
    </a>
  );
}
