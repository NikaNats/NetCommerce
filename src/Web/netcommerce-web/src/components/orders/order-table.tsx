import { ChevronRight } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';

import { StatusPill } from '@/components/status-pill';
import { getI18n } from '@/lib/i18n/server';
import { mapOrderStatus } from '@/lib/orders/order-status';
import type { OrderSummary } from '@/lib/orders/orders.server';

/** The shopper's orders. Each row is one link, so it is easy to hit on a phone. */
export async function OrderList({ orders }: { orders: OrderSummary[] }) {
  const { t, money, date } = await getI18n();
  return (
    <ul className="divide-y divide-line-2 border-y border-line-2">
      {orders.map((order) => (
        <li key={order.id}>
          <Link
            href={`/orders/${order.id}` as Route}
            className="group -mx-3 grid grid-cols-[1fr_auto_1.25rem] items-center gap-x-4 gap-y-2 rounded-lg px-3 py-5 transition-colors hover:bg-hover md:grid-cols-[1.4fr_1fr_1fr_1.25rem]"
          >
            <span className="min-w-0">
              <span className="block truncate font-medium">{order.orderNumber}</span>
              <span className="text-caption text-fg-3">
                <time dateTime={order.createdAt}>{date(order.createdAt)}</time>, {t.orders.items(order.itemCount)}
              </span>
            </span>
            <span className="row-start-2 flex flex-wrap gap-2 md:row-start-auto">
              <StatusPill status={mapOrderStatus(order.status)} />
              {order.refundedAt ? <span className="text-caption text-fg-2">{t.orders.refunded}</span> : null}
            </span>
            <span className="text-right font-semibold whitespace-nowrap tabular-nums">
              {money(order.totalAmount, order.currency)}
            </span>
            <ChevronRight size={18} strokeWidth={1.75} aria-hidden="true" className="text-fg-3" />
          </Link>
        </li>
      ))}
    </ul>
  );
}

/** All orders, for the people who run the shop. */
export async function ShopOrderTable({ orders }: { orders: OrderSummary[] }) {
  const { t, money, date } = await getI18n();
  return (
    <div className="table-scroll">
      <table className="table">
        <thead>
          <tr>
            <th scope="col">{t.orders.order}</th>
            <th scope="col">{t.orders.customer}</th>
            <th scope="col">{t.orders.placed}</th>
            <th scope="col">{t.orders.status}</th>
            <th scope="col" className="cell-end">
              {t.orders.total}
            </th>
          </tr>
        </thead>
        <tbody>
          {orders.map((order) => (
            <tr key={order.id}>
              <th scope="row">
                <Link className="hover:underline" href={`/admin/orders/${order.id}` as Route}>
                  {order.orderNumber}
                </Link>
                <span className="cell-note">{t.orders.items(order.itemCount)}</span>
              </th>
              <td>{order.customerName ?? '—'}</td>
              <td className="whitespace-nowrap">
                <time dateTime={order.createdAt}>{date(order.createdAt)}</time>
              </td>
              <td>
                <StatusPill status={mapOrderStatus(order.status)} />
                {order.refundedAt ? <span className="cell-note">{t.orders.refunded}</span> : null}
              </td>
              <td className="cell-end figure">{money(order.totalAmount, order.currency)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
