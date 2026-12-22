export type SearchParams = Record<string, string | string[] | undefined>;

/** A repeated parameter (`?q=a&q=b`) arrives as an array; the first value wins. */
export function firstParam(value: string | string[] | undefined): string | undefined {
  return Array.isArray(value) ? value[0] : value;
}

/** A positive page number; anything else in the query string means page 1. */
export function pageNumber(value: string | string[] | undefined): number {
  const page = Math.floor(Number(firstParam(value) ?? '1'));
  return Number.isFinite(page) && page > 0 ? page : 1;
}
