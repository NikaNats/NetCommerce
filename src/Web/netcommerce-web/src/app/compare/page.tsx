import type { Metadata } from 'next';

import { Comparison } from '@/app/compare/comparison';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.compare.title, robots: { index: false } };
}

export default async function Page() {
  const { t } = await getI18n();
  return (
    <main id="main" className="container-page page">
      <h1>{t.compare.title}</h1>
      <Comparison />
    </main>
  );
}
