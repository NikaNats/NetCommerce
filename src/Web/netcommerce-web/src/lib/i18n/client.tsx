'use client';

import { createContext, useContext, useMemo, type ReactNode } from 'react';

import { createI18n, type I18n } from '@/lib/i18n';
import { DEFAULT_LOCALE, type Locale } from '@/lib/i18n/locale';

const LocaleContext = createContext<Locale>(DEFAULT_LOCALE);

/**
 * Only the language code crosses from the server: the texts contain functions,
 * which cannot be passed to a Client Component.
 */
export function LocaleProvider({ locale, children }: { locale: Locale; children: ReactNode }) {
  return <LocaleContext.Provider value={locale}>{children}</LocaleContext.Provider>;
}

/** The visitor's language, for Client Components. */
export function useI18n(): I18n {
  const locale = useContext(LocaleContext);
  return useMemo(() => createI18n(locale), [locale]);
}
