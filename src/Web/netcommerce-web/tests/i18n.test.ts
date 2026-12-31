import { describe, expect, it } from 'vitest';

import { formatInstant } from '@/lib/format/date';
import { createI18n } from '@/lib/i18n';
import { normalizeLocale } from '@/lib/i18n/locale';
import { en } from '@/lib/i18n/messages/en';
import { ka } from '@/lib/i18n/messages/ka';
import { legalEn } from '@/lib/i18n/messages/legal-en';
import { legalKa } from '@/lib/i18n/messages/legal-ka';
import { cardErrorMessage } from '@/lib/orders/card-error';

const SHOP = {
  legalName: 'შპს მაღაზია',
  identificationNumber: '404000000',
  address: 'თბილისი',
  email: 'a@shop.test',
  phone: '1',
  vatRegistered: true,
  retentionYears: 3,
  deliveryCountries: 'GE',
};

/** Every text as `path -> value`; functions are called with sample arguments. */
function texts(node: unknown, path = ''): Map<string, string> {
  if (typeof node === 'string') return new Map([[path, node]]);
  if (typeof node === 'function') {
    const argument = path.endsWith('.sections') ? SHOP : '1';
    return texts(node(argument, '1'), path);
  }
  return new Map(
    Object.entries(node as object).flatMap(([key, value]) => [...texts(value, `${path}.${key}`)]),
  );
}

describe('message catalog', () => {
  const georgian = texts({ ...ka, legal: legalKa });
  const english = texts({ ...en, legal: legalEn });

  it('has the same texts in both languages', () => {
    expect([...english.keys()].sort()).toEqual([...georgian.keys()].sort());
  });

  it('has no empty text', () => {
    // The full stop after a link is the only text that may be this short.
    for (const [path, text] of [...georgian, ...english]) expect(text, path).not.toBe('');
  });

  it('is Georgian in Georgian and English in English', () => {
    for (const [path, text] of georgian) {
      if (path.endsWith('.after') || path.endsWith('.href')) continue;
      expect(text, path).toMatch(/[ა-ჰ]/);
    }
    for (const [path, text] of english) {
      expect(text.replace(SHOP.legalName, '').replace(SHOP.address, ''), path).not.toMatch(/[ა-ჰ]/);
    }
  });
});

describe('VAT', () => {
  const pages = (vatRegistered: boolean) =>
    [legalKa, legalEn].flatMap((legal) =>
      [legal.terms, legal.returns, legal.privacy].flatMap(({ sections }) =>
        sections({ ...SHOP, vatRegistered }).flatMap((section) => section.body ?? []),
      ),
    ).join(' ');

  it('is not mentioned on the legal pages of a shop that is not a VAT payer', () => {
    expect(pages(false)).not.toMatch(/დღგ|VAT/);
    expect(pages(true)).toMatch(/დღგ[^]*VAT/);
  });
});

describe('language choice', () => {
  it.each([undefined, '', 'ru', 'KA', null])('falls back to Georgian for %j', (value) => {
    expect(normalizeLocale(value)).toBe('ka');
  });

  it('accepts English', () => expect(normalizeLocale('en')).toBe('en'));

  it('formats money and dates in the same language as the texts', () => {
    const { t, money, date } = createI18n('ka');
    expect(t).toBe(ka);
    expect(money(25, 'GEL')).toBe('25,00\u00A0₾');
    expect(date('2026-12-22T10:00:00Z')).toBe('22 დეკემბერი, 2026');
  });

  it('formats an English date', () => {
    expect(formatInstant('2026-12-22T10:00:00Z', 'en')).toBe('22 December 2026');
  });
});

describe('cardErrorMessage', () => {
  it.each([
    [{ code: 'card_declined', decline_code: 'insufficient_funds' }, ka.card.funds],
    [{ code: 'card_declined', decline_code: 'generic_decline' }, ka.card.declined],
    [{ code: 'incomplete_number' }, ka.card.incomplete],
    [{ code: 'something_new' }, ka.card.other],
    [undefined, ka.card.other],
  ])('words %j', (error, expected) => {
    expect(cardErrorMessage(error, ka)).toBe(expected);
  });
});
