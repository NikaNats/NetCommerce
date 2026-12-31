import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { button } from '@/components/ui/button';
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
    <main id="main" className="container-page container-account page stack">
      <header className="flex flex-wrap items-center justify-between gap-4">
        <h1>{t.admin.products}</h1>
        <div>
          <Link className={button()} href={'/admin/products/new' as Route}>
            {t.admin.addProduct}
          </Link>
        </div>
      </header>

      <SearchForm action="/admin/products" search={search} placeholder={t.admin.productSearch} />

      <div className="table-scroll">
        <table className="table">
        <thead>
          <tr>
            <th scope="col">{t.admin.product}</th>
            <th scope="col">{t.orders.status}</th>
            <th scope="col" className="cell-end">{t.admin.price}</th>
          </tr>
        </thead>
        <tbody>
          {products.items.map((product) => (
            <tr key={product.id}>
              <th scope="row">
                <Link className="hover:underline" href={`/admin/products/${product.id}` as Route}>{product.name}</Link>
                <span className="cell-note">{product.sku}</span>
              </th>
              <td>{t.productStatus[product.status] ?? product.status}</td>
              <td className="cell-end figure">{money(product.price, product.currency)}</td>
            </tr>
          ))}
        </tbody>
        </table>
      </div>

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
