import Link from 'next/link';

import { ProductGrid } from '@/components/catalog/product-card';
import { ArrowIcon } from '@/components/icons';
import { searchProducts } from '@/lib/api/catalog.server';
import { getI18n } from '@/lib/i18n/server';

// Rendered per request: the API is not reachable while the image is built.
export const dynamic = 'force-dynamic';

/** Home: a first look at the catalog. */
export default async function HomePage() {
  const { t } = await getI18n();
  const products = await searchProducts({ pageSize: 8 }).catch(() => null);

  return (
    <main id="main" className="stack rail">
      <p className="lede">
        {t.home.lede}
      </p>

      {products ? (
        <ProductGrid products={products.items} />
      ) : (
        <p className="notice" role="status">
          {t.home.unavailable}
        </p>
      )}

      <div>
        <Link className="btn" href="/catalog">
          {t.home.seeAll} <ArrowIcon />
        </Link>
      </div>
    </main>
  );
}
