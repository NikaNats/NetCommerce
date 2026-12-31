import { formatInstant } from '@/lib/format/date';
import { formatMoney } from '@/lib/format/money';
import { en } from '@/lib/i18n/messages/en';
import { ka, type Messages } from '@/lib/i18n/messages/ka';
import type { Locale } from '@/lib/i18n/locale';

export type { Messages };

const MESSAGES: Record<Locale, Messages> = { ka, en };

export interface I18n {
  locale: Locale;
  /** The texts of the current language. */
  t: Messages;
  /** An amount on a bill: "420,00 ₾". */
  money: (amount: number, currency?: string | null) => string;
  /** A price to look at: "420 ₾". */
  price: (amount: number, currency?: string | null) => string;
  date: (iso: string) => string;
}

/** Texts and formats of one language. Works on the server and in the browser. */
export function createI18n(locale: Locale): I18n {
  return {
    locale,
    t: MESSAGES[locale],
    money: (amount, currency) => formatMoney(amount, currency, locale),
    price: (amount, currency) => formatMoney(amount, currency, locale, true),
    date: (iso) => formatInstant(iso, locale),
  };
}
