import Link from 'next/link';

import { ProductGrid } from '@/components/catalog/product-card';
import { ArrowIcon } from '@/components/icons';
import { searchProducts } from '@/lib/api/catalog.server';

// Rendered per request: the API is not reachable while the image is built.
export const dynamic = 'force-dynamic';

/** Home: a first look at the catalog. */
export default async function HomePage() {
  const products = await searchProducts({ pageSize: 8 }).catch(() => null);

  return (
    <main id="main" className="stack rail">
      <p className="lede">
        Stock is reserved before payment is taken, and you can cancel any order until it ships.
      </p>

      {products ? (
        <ProductGrid products={products.items} />
      ) : (
        <p className="notice" role="status">
          The shop is taking a short break. Please try again in a few minutes.
        </p>
      )}

      <div>
        <Link className="btn" href="/catalog">
          See all products <ArrowIcon />
        </Link>
      </div>
    </main>
  );
}
