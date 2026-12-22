import Link from 'next/link';
import type { Route } from 'next';
import { getI18n } from '@/lib/i18n/server';

/**
 * Not-found boundary for the whole app.
 *
 * Reached by `notFound()` from the product pages. Deliberately distinct from the
 * product-page outage notice: that one says "our fault, the item still exists",
 * and this one says "there is no such page". Collapsing the two would tell a
 * shopper an item was withdrawn when the service is merely unreachable.
 */
export default async function NotFound() {
  const { t } = await getI18n();

  return (
    <main id="main" className="stack rail">
      <section className="panel stack" aria-labelledby="nf-heading">
        <h1 id="nf-heading" className="heading-major">
          {t.notFound.title}
        </h1>
        <p style={{ margin: 0 }}>
          {t.notFound.body}
        </p>
        <div className="row">
          <Link className="btn" href={'/catalog' as Route}>
            {t.common.browseCatalog}
          </Link>
          <Link className="btn btn--ghost" href={'/' as Route}>
            {t.common.toHome}
          </Link>
        </div>
      </section>
    </main>
  );
}