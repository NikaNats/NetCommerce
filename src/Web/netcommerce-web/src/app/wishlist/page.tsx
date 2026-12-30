import type { Metadata } from 'next';

import { Wishlist } from '@/app/wishlist/wishlist';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.wishlist.title, robots: { index: false } };
}

export default async function Page() {
  const { t } = await getI18n();
  return (
    <main id="main" className="container-page page">
      <h1>{t.wishlist.title}</h1>
      <Wishlist />
    </main>
  );
}
