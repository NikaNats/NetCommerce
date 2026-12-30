/** Light is the default. The choice is a cookie, so the first paint already has it. */
export const THEMES = ['light', 'dark', 'system'] as const;

export type Theme = (typeof THEMES)[number];

export const THEME_COOKIE = 'nc_theme';

/** Anything unknown is light: the value comes from a cookie or a form. */
export function normalizeTheme(value: unknown): Theme {
  return THEMES.find((theme) => theme === value) ?? 'light';
}
