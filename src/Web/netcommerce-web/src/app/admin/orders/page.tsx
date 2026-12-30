import type { Metadata } from 'next';

import { SearchForm } from '@/components/admin/search-form';
import { VatTurnover } from '@/components/admin/vat-turnover';
import { ShopOrderTable } from '@/components/orders/order-table';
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
    <main id="main" className="container-page container-account page stack">
      <h1>{t.admin.orders}</h1>
      <VatTurnover />

      <SearchForm action="/admin/orders" search={search} placeholder={t.admin.orderSearch}>
        <label className="field">
          <span className="field-label">{t.orders.status}</span>
          <select name="status" defaultValue={statusName}>
            <option value="">{t.admin.all}</option>
            {Object.keys(ORDER_STATUS).map((name) => (
              <option key={name} value={name}>
                {describeStatus(name, t).label}
              </option>
            ))}
          </select>
        </label>
      </SearchForm>

      <p className="figure" role="status">
        {t.admin.orderCount(orders.pagination.totalCount)}
      </p>

      <ShopOrderTable orders={orders.items} />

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
