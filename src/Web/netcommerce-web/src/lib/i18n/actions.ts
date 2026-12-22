'use server';

import { cookies } from 'next/headers';

import { siteOrigin } from '@/lib/config';
import { LOCALE_COOKIE, LOCALE_MAX_AGE_SECONDS, normalizeLocale } from '@/lib/i18n/locale';

/** Remembers the chosen language. Setting a cookie makes Next render the page again. */
export async function setLocaleAction(form: FormData): Promise<void> {
  const store = await cookies();
  store.set(LOCALE_COOKIE, normalizeLocale(form.get('locale')), {
    httpOnly: true,
    sameSite: 'lax',
    secure: siteOrigin().startsWith('https:'),
    path: '/',
    maxAge: LOCALE_MAX_AGE_SECONDS,
  });
}
