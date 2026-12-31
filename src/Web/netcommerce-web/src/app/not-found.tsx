import Link from 'next/link';

import { LostParcelDrawing } from '@/components/illustrations';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { getI18n } from '@/lib/i18n/server';

/**
 * There is no such page. The product pages say something else during an outage, because then
 * the item still exists.
 */
export default async function NotFound() {
  const { t } = await getI18n();
  return (
    <main id="main" className="container-page page">
      <EmptyState
        heading="h1"
        illustration={<LostParcelDrawing />}
        title={t.notFound.title}
        actions={
          <>
            <Link className={button()} href="/catalog">
              {t.common.browseCatalog}
            </Link>
            <Link className={button({ variant: 'secondary' })} href="/">
              {t.common.toHome}
            </Link>
          </>
        }
      >
        {t.notFound.body}
      </EmptyState>
    </main>
  );
}
