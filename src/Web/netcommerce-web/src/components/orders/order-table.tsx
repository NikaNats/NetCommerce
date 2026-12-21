import Link from 'next/link';
import type { Route } from 'next';

import { StatusPill } from '@/components/status-pill';
import { formatInstant } from '@/lib/format/date';
import { formatMoney } from '@/lib/format/money';
import { mapOrderStatus } from '@/lib/orders/order-status';
import type { OrderSummary } from '@/lib/orders/orders.server';

/** Order list for the shopper; the shop passes `showCustomer` and its own link target. */
export function OrderTable({
  orders,
  hrefFor,
  showCustomer = false,
}: {
  orders: OrderSummary[];
  hrefFor: (orderId: string) => string;
  showCustomer?: boolean;
}) {
  return (
    <table className="basket">
      <thead>
        <tr>
          <th scope="col">Order</th>
          {showCustomer ? <th scope="col">Customer</th> : null}
          <th scope="col">Placed</th>
          <th scope="col">Status</th>
          <th scope="col">Total</th>
        </tr>
      </thead>
      <tbody>
        {orders.map((order) => (
          <tr key={order.id} className="basket__row">
            <th scope="row">
              <Link href={hrefFor(order.id) as Route}>{order.orderNumber}</Link>
              <span className="basket__sku">
                {order.itemCount} item{order.itemCount === 1 ? '' : 's'}
              </span>
            </th>
            {showCustomer ? <td>{order.customerName ?? '—'}</td> : null}
            <td>
              <time dateTime={order.createdAt}>{formatInstant(order.createdAt)}</time>
            </td>
            <td>
              <StatusPill status={mapOrderStatus(order.status)} />
              {order.refundedAt ? <span className="basket__sku">Refunded</span> : null}
            </td>
            <td className="basket__line-total figure">
              {formatMoney(order.totalAmount, order.currency)}
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
