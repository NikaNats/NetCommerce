import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { getLegalTexts } from '@/lib/i18n/legal.server';

export const dynamic = 'force-dynamic'; // seller details are set per environment

export async function generateMetadata(): Promise<Metadata> {
  return { title: (await getLegalTexts()).terms.title, alternates: { canonical: '/legal/terms' } };
}

export default function TermsPage() {
  return <LegalPage page="terms" />;
}
