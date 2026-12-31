'use server';

import { cookies } from 'next/headers';

import { siteOrigin } from '@/lib/config';
import { normalizeTheme, THEME_COOKIE } from '@/lib/theme/theme';

/** Remembers light, dark or the device's own setting. Setting a cookie renders the page again. */
export async function setThemeAction(form: FormData): Promise<void> {
  (await cookies()).set(THEME_COOKIE, normalizeTheme(form.get('theme')), {
    httpOnly: true,
    sameSite: 'lax',
    secure: siteOrigin().startsWith('https:'),
    path: '/',
    maxAge: 60 * 60 * 24 * 365,
  });
}
