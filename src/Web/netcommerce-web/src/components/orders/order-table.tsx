import Link from 'next/link';
import type { Route } from 'next';

import { StatusPill } from '@/components/status-pill';

import { mapOrderStatus } from '@/lib/orders/order-status';
import type { OrderSummary } from '@/lib/orders/orders.server';
import { getI18n } from '@/lib/i18n/server';

/** Order list for the shopper; the shop passes `showCustomer` and its own link target. */
export async function OrderTable({
  orders,
  hrefFor,
  showCustomer = false,
}: {
  orders: OrderSummary[];
  hrefFor: (orderId: string) => string;
  showCustomer?: boolean;
}) {
  const { t, money, date } = await getI18n();

  return (
    <table className="basket">
      <thead>
        <tr>
          <th scope="col">{t.orders.order}</th>
          {showCustomer ? <th scope="col">{t.orders.customer}</th> : null}
          <th scope="col">{t.orders.placed}</th>
          <th scope="col">{t.orders.status}</th>
          <th scope="col">{t.orders.total}</th>
        </tr>
      </thead>
      <tbody>
        {orders.map((order) => (
          <tr key={order.id} className="basket__row">
            <th scope="row">
              <Link href={hrefFor(order.id) as Route}>{order.orderNumber}</Link>
              <span className="basket__sku">
                {t.orders.items(order.itemCount)}
              </span>
            </th>
            {showCustomer ? <td>{order.customerName ?? '—'}</td> : null}
            <td>
              <time dateTime={order.createdAt}>{date(order.createdAt)}</time>
            </td>
            <td>
              <StatusPill status={mapOrderStatus(order.status)} />
              {order.refundedAt ? <span className="basket__sku">{t.orders.refunded}</span> : null}
            </td>
            <td className="basket__line-total figure">
              {money(order.totalAmount, order.currency)}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
