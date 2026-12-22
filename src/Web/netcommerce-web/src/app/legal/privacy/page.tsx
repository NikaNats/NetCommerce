import type { Metadata } from 'next';

import { LegalPage } from '@/components/legal/legal-page';
import { getI18n } from '@/lib/i18n/server';

export const dynamic = 'force-dynamic'; // seller details are set per environment

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.legal.privacy.title };
}

export default function PrivacyPage() {
  return <LegalPage page="privacy" />;
}
