'use client';

import dynamic from 'next/dynamic';
import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';

import type { MenuCategory } from '@/components/layout/mobile-menu';

/** Loaded when it is first opened: most visits never search. */
const SearchDialog = dynamic(() => import('@/components/search/search-dialog').then((file) => file.SearchDialog), {
  ssr: false,
});

const SearchContext = createContext<{ openSearch: () => void }>({ openSearch: () => {} });

export const useSearch = () => useContext(SearchContext);

export function SearchProvider({ categories, children }: { categories: readonly MenuCategory[]; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  const [wasOpened, setWasOpened] = useState(false);

  const openSearch = useCallback(() => {
    setWasOpened(true);
    setOpen(true);
  }, []);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.code === 'KeyK') {
        event.preventDefault();
        openSearch();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [openSearch]);

  const value = useMemo(() => ({ openSearch }), [openSearch]);
  return (
    <SearchContext value={value}>
      {children}
      {wasOpened ? <SearchDialog open={open} onOpenChange={setOpen} categories={categories} /> : null}
    </SearchContext>
  );
}
