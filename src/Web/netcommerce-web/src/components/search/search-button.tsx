'use client';

import { Search } from 'lucide-react';
import { useSyncExternalStore } from 'react';

import { useSearch } from '@/components/search/search-provider';
import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

const never = () => () => {};
const shortcut = () => (/Mac|iPhone|iPad/.test(navigator.platform) ? '⌘ K' : 'Ctrl K');

/**
 * Opens the search window: a field to click on a wide screen, an icon elsewhere. Without
 * JavaScript it is a link to the search on the catalog page.
 */
export function SearchButton() {
  const { t } = useI18n();
  const { openSearch } = useSearch();
  const keys = useSyncExternalStore(never, shortcut, () => 'Ctrl K');
  return (
    <a
      href="/catalog"
      aria-haspopup="dialog"
      aria-keyshortcuts="Control+K Meta+K"
      className={iconButton({
        className:
          'xl:mr-2 xl:w-64! xl:justify-start! xl:gap-2.5 xl:bg-muted xl:px-3 xl:text-sm xl:text-fg-2 xl:hover:bg-active',
      })}
      onClick={(event) => {
        event.preventDefault();
        openSearch();
      }}
    >
      <Search className="xl:size-4.5" size={20} strokeWidth={1.75} aria-hidden="true" />
      <span className="sr-only xl:not-sr-only">{t.common.search}</span>
      <kbd aria-hidden="true" className="ml-auto hidden font-sans text-xs text-fg-3 xl:inline">{keys}</kbd>
    </a>
  );
}
