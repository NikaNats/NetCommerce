import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { getLegalTexts } from '@/lib/i18n/legal.server';

export const dynamic = 'force-dynamic'; // seller details are set per environment

export async function generateMetadata(): Promise<Metadata> {
  return { title: (await getLegalTexts()).returns.title, alternates: { canonical: '/legal/returns' } };
}

/**
 * Follows articles 13 to 15 of the Law of Georgia on the Protection of Consumer Rights:
 * https://matsne.gov.ge/en/document/view/5420598
 */
export default function ReturnsPage() {
  return <LegalPage page="returns" />;
}
