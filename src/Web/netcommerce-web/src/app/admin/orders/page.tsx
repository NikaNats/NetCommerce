import type { Metadata } from 'next';

import { SearchForm } from '@/components/admin/search-form';
import { VatTurnover } from '@/components/admin/vat-turnover';
import { OrderTable } from '@/components/orders/order-table';
import { Pager } from '@/components/pager';
import { listOrders } from '@/lib/admin/shop.server';
import { requireAdmin } from '@/lib/auth/guards';
import { firstParam, pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { ORDER_STATUS, isKnownStatus } from '@/lib/orders/order-status';
import { describeStatus } from '@/lib/ui/status';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.orders };
}

export default async function AdminOrdersPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  await requireAdmin('/admin/orders');

  const { t } = await getI18n();
  const params = await searchParams;
  const search = firstParam(params.q)?.trim() || undefined;
  const statusName = firstParam(params.status) ?? '';
  const status = isKnownStatus(statusName) ? ORDER_STATUS[statusName] : undefined;
  const orders = await listOrders({ status, search, page: pageNumber(params.page) });

  return (
    <main id="main" className="stack rail">
      <h1 className="heading-major">{t.admin.orders}</h1>
      <VatTurnover />

      <SearchForm action="/admin/orders" search={search} placeholder={t.admin.orderSearch}>
        <label className="field-label" htmlFor="order-status-filter">
          {t.orders.status}
        </label>
        <select
          id="order-status-filter"
          className="searchbar__input"
          name="status"
          defaultValue={statusName}
        >
          <option value="">{t.admin.all}</option>
          {Object.keys(ORDER_STATUS).map((name) => (
            <option key={name} value={name}>
              {describeStatus(name, t).label}
            </option>
          ))}
        </select>
      </SearchForm>

      <p className="figure" role="status">
        {t.admin.orderCount(orders.pagination.totalCount)}
      </p>

      <OrderTable orders={orders.items} hrefFor={(id) => `/admin/orders/${id}`} showCustomer />

      <Pager
        pagination={orders.pagination}
        hrefFor={(page) =>
          `/admin/orders?${new URLSearchParams({ q: search ?? '', status: statusName, page: String(page) })}`
        }
        label={t.admin.orderPages}
      />
    </main>
  );
}
