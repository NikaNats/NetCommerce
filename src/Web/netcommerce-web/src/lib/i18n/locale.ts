/** Languages of the shop. Georgian is the default; the visitor can switch to English. */
export const LOCALES = ['ka', 'en'] as const;

export type Locale = (typeof LOCALES)[number];

export const DEFAULT_LOCALE: Locale = 'ka';

/** Set only when the visitor picks a language. Holds nothing but the choice. */
export const LOCALE_COOKIE = 'nc_locale';

export const LOCALE_MAX_AGE_SECONDS = 60 * 60 * 24 * 365;

/** Anything unknown is the default: the value comes from a cookie or a form. */
export function normalizeLocale(value: unknown): Locale {
  return LOCALES.find((locale) => locale === value) ?? DEFAULT_LOCALE;
}
