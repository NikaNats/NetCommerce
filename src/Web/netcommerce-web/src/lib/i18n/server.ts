import { cookies } from 'next/headers';

import { createI18n, type I18n } from '@/lib/i18n';
import { LOCALE_COOKIE, normalizeLocale } from '@/lib/i18n/locale';

/** The visitor's language, for Server Components, Server Actions and route handlers. */
export async function getI18n(): Promise<I18n> {
  const store = await cookies();
  return createI18n(normalizeLocale(store.get(LOCALE_COOKIE)?.value));
}
