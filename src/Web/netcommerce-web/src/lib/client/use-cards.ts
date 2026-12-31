import { useEffect, useState } from 'react';

import type { ProductCardData } from '@/lib/catalog/card';

/**
 * Current data for remembered products, in the order of `ids`. Null while the first answer is
 * on its way. An id without a product (no longer sold) is left out.
 */
export function useCards(ids: readonly string[] | null): ProductCardData[] | null {
  const [known, setKnown] = useState<ReadonlyMap<string, ProductCardData | null>>(new Map());
  const missing = (ids ?? []).filter((id) => !known.has(id)).join(',');

  useEffect(() => {
    if (!missing) return;
    const wanted = missing.split(',');
    const request = new AbortController();
    fetch(`/api/bff/products?${wanted.map((id) => `id=${encodeURIComponent(id)}`).join('&')}`, {
      signal: request.signal,
    })
      .then((response) => (response.ok ? (response.json() as Promise<ProductCardData[]>) : []))
      .catch(() => [])
      .then((cards) => {
        if (request.signal.aborted) return;
        setKnown((before) => {
          const after = new Map(before);
          for (const id of wanted) after.set(id, cards.find((card) => card.id === id) ?? null);
          return after;
        });
      });
    return () => request.abort();
  }, [missing]);

  if (ids === null || missing) return null;
  return ids.map((id) => known.get(id)).filter((card): card is ProductCardData => Boolean(card));
}
