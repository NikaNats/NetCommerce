import { legalEn } from '@/lib/i18n/messages/legal-en';
import { legalKa, type LegalMessages } from '@/lib/i18n/messages/legal-ka';
import { getI18n } from '@/lib/i18n/server';

/** The legal texts in the visitor's language. */
export async function getLegalTexts(): Promise<LegalMessages> {
  return (await getI18n()).locale === 'en' ? legalEn : legalKa;
}
