import { formatMoney } from '@/lib/format/money';
import type { OrderDetails } from '@/lib/orders/orders.server';

/** What was ordered, what it cost and how it travels. Shared by the shopper and the shop. */
export function OrderReceipt({ order }: { order: OrderDetails }) {
  const money = (amount: number) => formatMoney(amount, order.currency ?? null);

  return (
    <section className="stack" aria-labelledby="receipt-heading">
      <h2 id="receipt-heading" className="heading-minor">
        Items
      </h2>
      <table className="basket">
        <thead>
          <tr>
            <th scope="col">Product</th>
            <th scope="col">Quantity</th>
            <th scope="col">Unit price</th>
          </tr>
        </thead>
        <tbody>
          {(order.items ?? []).map((item) => (
            <tr key={item.productId} className="basket__row">
              <th scope="row" className="basket__name">
                {item.title}
              </th>
              <td>× {item.quantity}</td>
              <td className="basket__unit figure">{money(item.unitPrice)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="figure">
        Total: {money(order.totalAmount)}
        {order.shippingAmount > 0 ? ` (shipping ${money(order.shippingAmount)})` : ''}
      </p>
      {order.trackingNumber ? (
        <p className="figure">
          Sent with {order.carrier ?? 'courier'}, tracking number {order.trackingNumber}
        </p>
      ) : null}
      {order.refundedAt ? (
        <p className="notice" role="status">
          This order was refunded in full. The bank may take a few days to show it.
        </p>
      ) : null}
    </section>
  );
}
