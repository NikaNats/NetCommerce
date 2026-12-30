import { Geist_Mono, Inter, Noto_Sans_Georgian } from 'next/font/google';

/**
 * next/font/google downloads the families at build time and serves them from this origin, so
 * the page makes no third-party request and the Content Security Policy stays `font-src 'self'`.
 * All three are variable fonts: one file covers every weight.
 */
const latin = Inter({
  subsets: ['latin'],
  display: 'swap',
  variable: '--loaded-latin',
});

/** Inter has no Georgian letters. */
const georgian = Noto_Sans_Georgian({
  subsets: ['georgian'],
  display: 'swap',
  variable: '--loaded-georgian',
});

/** Product and order codes only, so it is not worth delaying the first paint for. */
const mono = Geist_Mono({
  subsets: ['latin'],
  display: 'swap',
  preload: false,
  variable: '--loaded-mono',
});

/** Classes for <html> that publish the families as `--loaded-*`, which globals.css uses. */
export const fontVariablesClassName = [latin, georgian, mono].map((font) => font.variable).join(' ');
