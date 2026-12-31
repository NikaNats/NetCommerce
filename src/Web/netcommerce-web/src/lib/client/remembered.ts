import { useSyncExternalStore } from 'react';

import { MAX_REMEMBERED } from '@/lib/client/limits';

/**
 * Short lists kept in this browser: product ids or search words, newest first. The server is
 * never told whose they are.
 */
class RememberedList {
  private items: readonly string[] | null = null;
  private readonly listeners = new Set<() => void>();

  constructor(
    private readonly key: string,
    readonly limit: number,
  ) {}

  read = (): readonly string[] => {
    this.items ??= this.load();
    return this.items;
  };

  add(item: string): void {
    this.save([item, ...this.read().filter((other) => other !== item)].slice(0, this.limit));
  }

  remove(item: string): void {
    this.save(this.read().filter((other) => other !== item));
  }

  clear(): void {
    this.save([]);
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    window.addEventListener('storage', this.onStorage);
    return () => {
      this.listeners.delete(listener);
      if (this.listeners.size === 0) window.removeEventListener('storage', this.onStorage);
    };
  };

  /** Another tab changed the list. */
  private readonly onStorage = (event: StorageEvent) => {
    if (event.key !== this.key && event.key !== null) return;
    this.items = null;
    this.listeners.forEach((listener) => listener());
  };

  private load(): readonly string[] {
    try {
      const saved: unknown = JSON.parse(localStorage.getItem(this.key) ?? '[]');
      return Array.isArray(saved) ? saved.filter((item) => typeof item === 'string').slice(0, this.limit) : EMPTY;
    } catch {
      return EMPTY;
    }
  }

  private save(items: readonly string[]): void {
    this.items = items;
    try {
      localStorage.setItem(this.key, JSON.stringify(items));
    } catch {
      // Private mode or a full disk: the list then lasts until the page is closed.
    }
    this.listeners.forEach((listener) => listener());
  }
}

const EMPTY: readonly string[] = [];

export const wishlist = new RememberedList('nc_wishlist', MAX_REMEMBERED);
export const comparison = new RememberedList('nc_compare', 4);
export const recentlyViewed = new RememberedList('nc_recent', 12);
export const recentSearches = new RememberedList('nc_searches', 6);

/** Null until the browser's copy is read, because the server does not know the list. */
export function useRemembered(list: RememberedList): readonly string[] | null {
  return useSyncExternalStore<readonly string[] | null>(list.subscribe, list.read, () => null);
}
