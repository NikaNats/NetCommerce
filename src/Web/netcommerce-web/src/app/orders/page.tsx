import type { Metadata, Route } from 'next';
import Link from 'next/link';

import { ParcelDrawing } from '@/components/illustrations';
import { OrderList } from '@/components/orders/order-table';
import { Pager } from '@/components/pager';
import { button } from '@/components/ui/button';
import { EmptyState } from '@/components/ui/empty-state';
import { requireAccount } from '@/lib/auth/guards';
import { getI18n } from '@/lib/i18n/server';
import { pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { getMyOrders } from '@/lib/orders/orders.server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.orders.title, robots: { index: false } };
}

/** The shopper's account page: their orders and sign-out. */
export default async function MyOrdersPage({ searchParams }: { searchParams: Promise<SearchParams> }) {
  const { t } = await getI18n();
  const account = await requireAccount('/orders');
  // Staff accounts may lack the customer role, and the API lists orders for customers only.
  const orders = account.realm_roles.includes('customer')
    ? await getMyOrders(pageNumber((await searchParams).page))
    : null;

  return (
    <main id="main" className="container-page container-account page">
      <header className="mb-8 flex flex-wrap items-end justify-between gap-x-8 gap-y-4">
        <div className="min-w-0">
          <h1>{t.orders.title}</h1>
          <p className="mt-2 text-secondary break-words text-fg-2">{t.orders.signedInAs(account.username)}</p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Link className={button({ variant: 'secondary' })} href={'/wishlist' as Route}>
            {t.wishlist.title}
          </Link>
          {account.realm_roles.includes('admin') || account.second_factor_missing ? (
            <Link className={button({ variant: 'secondary' })} href={'/admin/orders' as Route}>
              {t.orders.manage}
            </Link>
          ) : null}
          <form action="/api/auth/logout" method="post">
            <button className={button({ variant: 'ghost' })} type="submit">
              {t.orders.signOut}
            </button>
          </form>
        </div>
      </header>

      {orders && orders.items.length > 0 ? (
        <OrderList orders={orders.items} />
      ) : (
        <EmptyState
          illustration={<ParcelDrawing />}
          title={t.orders.none}
          actions={
            <Link className={button()} href="/catalog">
              {t.common.browseCatalog}
            </Link>
          }
        />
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
