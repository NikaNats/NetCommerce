'use client';

import * as Dialog from '@radix-ui/react-dialog';
import { Clock, Search, X } from 'lucide-react';
import { useRouter } from 'next/navigation';
import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import type { Route } from 'next';
import { clsx } from 'clsx';

import { ProductImage } from '@/components/catalog/product-image';
import { NoResultsDrawing } from '@/components/illustrations';
import type { MenuCategory } from '@/components/layout/mobile-menu';
import { iconButton, Spinner } from '@/components/ui/button';
import { Overlay } from '@/components/ui/sheet';
import type { ProductCardData } from '@/lib/catalog/card';
import { recentlyViewed, recentSearches, useRemembered } from '@/lib/client/remembered';
import { useCards } from '@/lib/client/use-cards';
import { useI18n } from '@/lib/i18n/client';

interface Results {
  search: string;
  products: ProductCardData[];
  total: number;
}

type Choice =
  | { kind: 'words'; key: string; text: string }
  | { kind: 'link'; key: string; text: string; href: string }
  | { kind: 'product'; key: string; product: ProductCardData };

const TYPING_PAUSE_MS = 180;
const SHOWN_RECENT_PRODUCTS = 4;

/**
 * Search from anywhere (Ctrl+K). The focus stays in the field, and the arrow keys move through
 * the suggestions below it, as in a command palette.
 */
export function SearchDialog({
  open,
  onOpenChange,
  categories,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  categories: readonly MenuCategory[];
}) {
  const { t } = useI18n();
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Overlay />
        <Dialog.Content
          aria-describedby={undefined}
          className="fixed inset-0 z-50 flex flex-col bg-raised shadow-lg outline-none data-[state=open]:animate-pop-in md:inset-x-0 md:top-[12vh] md:bottom-auto md:mx-auto md:max-h-[70vh] md:w-[40rem] md:rounded-2xl"
        >
          <Dialog.Title className="sr-only">{t.search.title}</Dialog.Title>
          <SearchPanel categories={categories} close={() => onOpenChange(false)} />
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function SearchPanel({ categories, close }: { categories: readonly MenuCategory[]; close: () => void }) {
  const { t, price } = useI18n();
  const router = useRouter();
  const listId = useId();
  const input = useRef<HTMLInputElement>(null);
  const [text, setText] = useState('');
  const [active, setActive] = useState(-1);
  const search = text.trim();
  const { results, failed, searching } = useSuggestions(search);

  const savedSearches = useRemembered(recentSearches) ?? [];
  const viewedIds = useRemembered(recentlyViewed);
  const viewed = useCards(useMemo(() => viewedIds?.slice(0, SHOWN_RECENT_PRODUCTS) ?? null, [viewedIds]));

  const groups: { title: string; choices: Choice[] }[] = search
    ? [
        {
          title: t.nav.categories,
          choices: categories
            .filter((category) => category.name.toLowerCase().includes(search.toLowerCase()))
            .map((category) => ({ kind: 'link', key: category.id, text: category.name, href: category.href })),
        },
        {
          title: t.search.products,
          choices: (results?.products ?? []).map((product) => ({ kind: 'product', key: product.id, product })),
        },
      ]
    : [
        {
          title: t.search.recent,
          choices: savedSearches.map((words) => ({ kind: 'words', key: `words-${words}`, text: words })),
        },
        {
          title: t.nav.categories,
          choices: categories.map((category) => ({
            kind: 'link',
            key: category.id,
            text: category.name,
            href: category.href,
          })),
        },
        {
          title: t.recentlyViewed.title,
          choices: (viewed ?? []).map((product) => ({ kind: 'product', key: product.id, product })),
        },
      ];
  const shown = groups.filter((group) => group.choices.length > 0);
  const choices = shown.flatMap((group) => group.choices);
  const optionId = (key: string) => `${listId}-${key}`;
  const activeChoice = choices[active];

  const go = (href: string) => {
    close();
    router.push(href as Route);
  };
  const searchFor = (words: string) => {
    recentSearches.add(words);
    go(`/catalog?q=${encodeURIComponent(words)}`);
  };
  const choose = (choice: Choice) => {
    if (choice.kind === 'words') return searchFor(choice.text);
    if (choice.kind === 'link') return go(choice.href);
    if (search) recentSearches.add(search);
    go(choice.product.href);
  };

  function onKeyDown(event: KeyboardEvent) {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      if (choices.length === 0) return;
      const step = event.key === 'ArrowDown' ? 1 : -1;
      // -1 is the field itself, so the arrows go around through it.
      const next = active + step;
      setActive(next >= choices.length ? -1 : next < -1 ? choices.length - 1 : next);
    }
  }

  useEffect(() => {
    if (activeChoice) document.getElementById(optionId(activeChoice.key))?.scrollIntoView({ block: 'nearest' });
  });

  return (
    <>
      <form
        role="search"
        action="/catalog"
        className="flex shrink-0 items-center gap-3 border-b border-line-2 px-4"
        onSubmit={(event) => {
          event.preventDefault();
          if (activeChoice) choose(activeChoice);
          else if (search) searchFor(search);
        }}
      >
        <Search size={20} strokeWidth={1.75} aria-hidden="true" className="shrink-0 text-fg-3" />
        <input
          ref={input}
          name="q"
          type="search"
          autoFocus
          autoComplete="off"
          enterKeyHint="search"
          maxLength={100}
          value={text}
          placeholder={t.search.placeholder}
          aria-label={t.search.title}
          role="combobox"
          aria-expanded={choices.length > 0}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={activeChoice ? optionId(activeChoice.key) : undefined}
          onKeyDown={onKeyDown}
          onChange={(event) => {
            setText(event.target.value);
            setActive(-1);
          }}
          className="h-16 min-w-0 flex-1 bg-transparent text-lg outline-none placeholder:text-fg-3 focus-visible:outline-none"
        />
        {searching ? <Spinner /> : null}
        {text ? (
          <button
            type="button"
            className="touch rounded-sm px-2 py-1 text-caption text-fg-2 hover:bg-hover"
            onClick={() => {
              setText('');
              input.current?.focus();
            }}
          >
            {t.search.clear}
          </button>
        ) : null}
        <Dialog.Close className={iconButton({ className: '-mr-2' })} aria-label={t.common.close}>
          <X size={20} strokeWidth={1.75} aria-hidden="true" />
        </Dialog.Close>
      </form>

      <p role="status" className="sr-only">
        {search && results?.search === search ? t.search.found(results.total) : ''}
      </p>

      <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain p-2">
        <div id={listId} role="listbox" aria-label={t.search.title}>
          {shown.map((group, at) => (
            <div key={group.title} role="group" aria-labelledby={`${listId}-group-${at}`} className="pb-2">
              <div id={`${listId}-group-${at}`} className="px-3 pt-3 pb-1 text-caption text-fg-3">
                {group.title}
              </div>
              {group.choices.map((choice) => (
                <div
                  key={choice.key}
                  id={optionId(choice.key)}
                  role="option"
                  aria-selected={choice === activeChoice}
                  onPointerMove={() => setActive(choices.indexOf(choice))}
                  onClick={() => choose(choice)}
                  className={clsx(
                    'flex min-h-11 cursor-pointer items-center gap-3 rounded-md px-3 py-1.5',
                    choice === activeChoice && 'bg-hover',
                  )}
                >
                  {choice.kind === 'product' ? (
                    <ProductRow product={choice.product} price={price(choice.product.price, choice.product.currency)} />
                  ) : (
                    <>
                      {choice.kind === 'words' ? (
                        <Clock size={16} strokeWidth={1.75} aria-hidden="true" className="text-fg-3" />
                      ) : null}
                      <span className="text-[0.9375rem]">{choice.text}</span>
                    </>
                  )}
                </div>
              ))}
            </div>
          ))}
        </div>

        {!search && savedSearches.length > 0 ? (
          <button
            type="button"
            className="mx-3 mb-2 text-caption text-fg-2 underline underline-offset-4"
            onClick={() => recentSearches.clear()}
          >
            {t.search.clearRecent}
          </button>
        ) : null}
        {!search ? <p className="px-3 pt-2 pb-3 text-caption text-fg-3">{t.search.hint}</p> : null}

        {failed ? (
          <p role="alert" className="px-3 py-8 text-center text-secondary text-fg-2">
            {t.search.failed}
          </p>
        ) : null}

        {search && results?.search === search && results.total === 0 && shown.length === 0 ? (
          <div className="grid justify-items-center px-3 py-8 text-center">
            <div className="w-40">
              <NoResultsDrawing />
            </div>
            <p className="mt-4 font-medium">{t.catalog.empty}</p>
            <p className="text-secondary text-fg-2">{t.search.hint}</p>
          </div>
        ) : null}
      </div>

      {search && results && results.total > 0 ? (
        <button
          type="button"
          onClick={() => searchFor(search)}
          className="min-h-12 shrink-0 border-t border-line-2 px-5 text-left text-sm font-medium transition-colors hover:bg-hover"
        >
          {t.search.seeAll(results.total)}
        </button>
      ) : null}
    </>
  );
}

function ProductRow({ product, price }: { product: ProductCardData; price: string }) {
  return (
    <>
      <span className="relative size-12 shrink-0 overflow-hidden rounded-sm bg-muted">
        <ProductImage src={product.imageUrl} alt="" sizes="48px" />
      </span>
      <span className="min-w-0 flex-1">
        <span className="line-clamp-2 text-[0.9375rem] leading-snug">{product.name}</span>
        <span className="block truncate text-caption text-fg-3">{product.categoryName}</span>
      </span>
      <span className="shrink-0 text-sm font-medium tabular-nums">{price}</span>
    </>
  );
}

/** Asks the shop shortly after the last key. The previous answer stays visible until then. */
function useSuggestions(search: string) {
  const [results, setResults] = useState<Results | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    if (!search) {
      setResults(null);
      setFailed(false);
      return;
    }
    const request = new AbortController();
    const timer = setTimeout(async () => {
      try {
        const response = await fetch(`/api/bff/search?q=${encodeURIComponent(search)}`, { signal: request.signal });
        if (!response.ok) throw new Error(String(response.status));
        setResults({ search, ...((await response.json()) as Omit<Results, 'search'>) });
        setFailed(false);
      } catch {
        if (!request.signal.aborted) setFailed(true);
      }
    }, TYPING_PAUSE_MS);
    return () => {
      clearTimeout(timer);
      request.abort();
    };
  }, [search]);

  return { results, failed, searching: Boolean(search) && !failed && results?.search !== search };
}
