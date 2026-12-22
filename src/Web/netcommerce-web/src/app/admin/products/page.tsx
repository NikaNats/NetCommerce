import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { SearchForm } from '@/components/admin/search-form';
import { Pager } from '@/components/pager';
import { listProducts } from '@/lib/admin/shop.server';
import { requireAdmin } from '@/lib/auth/guards';
import { formatMoney } from '@/lib/format/money';
import { firstParam, pageNumber, type SearchParams } from '@/lib/navigation/search-params';

export const metadata: Metadata = { title: 'Products' };

export default async function AdminProductsPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  await requireAdmin('/admin/products');

  const params = await searchParams;
  const search = firstParam(params.q)?.trim() || undefined;
  const products = await listProducts(search, pageNumber(params.page));

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">Products</h1>
        <div>
          <Link className="btn" href={'/admin/products/new' as Route}>
            Add a product
          </Link>
        </div>
      </header>

      <SearchForm action="/admin/products" search={search} placeholder="Name or SKU" />

      <table className="basket">
        <thead>
          <tr>
            <th scope="col">Product</th>
            <th scope="col">Status</th>
            <th scope="col">Price</th>
          </tr>
        </thead>
        <tbody>
          {products.items.map((product) => (
            <tr key={product.id} className="basket__row">
              <th scope="row">
                <Link href={`/admin/products/${product.id}` as Route}>{product.name}</Link>
                <span className="basket__sku">{product.sku}</span>
              </th>
              <td>{product.status}</td>
              <td className="figure">{formatMoney(product.price, product.currency)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <Pager
        pagination={products.pagination}
        hrefFor={(page) =>
          `/admin/products?${new URLSearchParams({ q: search ?? '', page: String(page) })}`
        }
        label="Product pages"
      />
    </main>
  );
}
