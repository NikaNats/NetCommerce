import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { OrderTable } from '@/components/orders/order-table';
import { Pager } from '@/components/pager';
import { requireAccount } from '@/lib/auth/guards';
import { pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { getMyOrders } from '@/lib/orders/orders.server';

export const metadata: Metadata = { title: 'My orders' };

/** The shopper's account page: their orders and sign-out. */
export default async function MyOrdersPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  const account = await requireAccount('/orders');
  // Staff accounts may lack the customer role, and the API lists orders for customers only.
  const orders = account.realm_roles.includes('customer')
    ? await getMyOrders(pageNumber((await searchParams).page))
    : null;

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">My orders</h1>
        <div className="row">
          <span>Signed in as {account.username}</span>
          {account.realm_roles.includes('admin') ? (
            <Link className="btn btn--ghost" href={'/admin/orders' as Route}>
              Manage the shop
            </Link>
          ) : null}
          <form action="/api/auth/logout" method="post">
            <button className="btn btn--ghost" type="submit">
              Sign out
            </button>
          </form>
        </div>
      </header>

      {orders && orders.items.length > 0 ? (
        <OrderTable orders={orders.items} hrefFor={(id) => `/orders/${id}`} />
      ) : (
        <p>
          You have no orders yet. <Link href="/catalog">Browse the catalog</Link>
        </p>
      )}

      {orders ? (
        <Pager
          pagination={orders.pagination}
          hrefFor={(target) => `/orders?page=${target}`}
          label="Order pages"
        />
      ) : null}
    </main>
  );
}
