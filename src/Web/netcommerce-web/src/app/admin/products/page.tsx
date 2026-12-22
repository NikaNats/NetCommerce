import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { SearchForm } from '@/components/admin/search-form';
import { Pager } from '@/components/pager';
import { listProducts } from '@/lib/admin/shop.server';
import { requireAdmin } from '@/lib/auth/guards';

import { firstParam, pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.products };
}

export default async function AdminProductsPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  await requireAdmin('/admin/products');

  const { t, money } = await getI18n();
  const params = await searchParams;
  const search = firstParam(params.q)?.trim() || undefined;
  const products = await listProducts(search, pageNumber(params.page));

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">{t.admin.products}</h1>
        <div>
          <Link className="btn" href={'/admin/products/new' as Route}>
            {t.admin.addProduct}
          </Link>
        </div>
      </header>

      <SearchForm action="/admin/products" search={search} placeholder={t.admin.productSearch} />

      <table className="basket">
        <thead>
          <tr>
            <th scope="col">{t.admin.product}</th>
            <th scope="col">{t.orders.status}</th>
            <th scope="col">{t.admin.price}</th>
          </tr>
        </thead>
        <tbody>
          {products.items.map((product) => (
            <tr key={product.id} className="basket__row">
              <th scope="row">
                <Link href={`/admin/products/${product.id}` as Route}>{product.name}</Link>
                <span className="basket__sku">{product.sku}</span>
              </th>
              <td>{t.productStatus[product.status] ?? product.status}</td>
              <td className="figure">{money(product.price, product.currency)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <Pager
        pagination={products.pagination}
        hrefFor={(page) =>
          `/admin/products?${new URLSearchParams({ q: search ?? '', page: String(page) })}`
        }
        label={t.admin.productPages}
      />
    </main>
  );
}
