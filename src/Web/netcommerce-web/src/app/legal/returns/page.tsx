import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { getI18n } from '@/lib/i18n/server';

export const dynamic = 'force-dynamic'; // seller details are set per environment

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.legal.returns.title };
}

/**
 * Follows articles 13 to 15 of the Law of Georgia on the Protection of Consumer Rights:
 * https://matsne.gov.ge/en/document/view/5420598
 */
export default function ReturnsPage() {
  return <LegalPage page="returns" />;
}
