import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { OrderTable } from '@/components/orders/order-table';
import { Pager } from '@/components/pager';
import { requireAccount } from '@/lib/auth/guards';
import { pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { getMyOrders } from '@/lib/orders/orders.server';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.orders.title };
}

/** The shopper's account page: their orders and sign-out. */
export default async function MyOrdersPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  const { t } = await getI18n();
  const account = await requireAccount('/orders');
  // Staff accounts may lack the customer role, and the API lists orders for customers only.
  const orders = account.realm_roles.includes('customer')
    ? await getMyOrders(pageNumber((await searchParams).page))
    : null;

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">{t.orders.title}</h1>
        <div className="row">
          <span>{t.orders.signedInAs(account.username)}</span>
          {account.realm_roles.includes('admin') || account.second_factor_missing ? (
            <Link className="btn btn--ghost" href={'/admin/orders' as Route}>
              {t.orders.manage}
            </Link>
          ) : null}
          <form action="/api/auth/logout" method="post">
            <button className="btn btn--ghost" type="submit">
              {t.orders.signOut}
            </button>
          </form>
        </div>
      </header>

      {orders && orders.items.length > 0 ? (
        <OrderTable orders={orders.items} hrefFor={(id) => `/orders/${id}`} />
      ) : (
        <p>
          {t.orders.none} <Link href="/catalog">{t.common.browseCatalog}</Link>
        </p>
      )}

      {orders ? (
        <Pager
          pagination={orders.pagination}
          hrefFor={(target) => `/orders?page=${target}`}
          label={t.orders.pages}
        />
      ) : null}
    </main>
  );
}
