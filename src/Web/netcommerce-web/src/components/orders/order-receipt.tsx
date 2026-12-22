
import type { OrderDetails } from '@/lib/orders/orders.server';
import { getI18n } from '@/lib/i18n/server';

/** What was ordered, what it cost and how it travels. Shared by the shopper and the shop. */
export async function OrderReceipt({ order }: { order: OrderDetails }) {
  const { t, money: format } = await getI18n();
  const money = (amount: number) => format(amount, order.currency);

  return (
    <section className="stack" aria-labelledby="receipt-heading">
      <h2 id="receipt-heading" className="heading-minor">
        {t.order.items}
      </h2>
      <table className="basket">
        <thead>
          <tr>
            <th scope="col">{t.order.product}</th>
            <th scope="col">{t.order.quantity}</th>
            <th scope="col">{t.order.unitPrice}</th>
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
        {t.order.total(
          money(order.totalAmount),
          order.shippingAmount > 0 ? money(order.shippingAmount) : null,
        )}
        {order.taxAmount ? ` ${t.checkout.vatPart}: ${money(order.taxAmount)}.` : null}
      </p>
      {order.trackingNumber ? (
        <p className="figure">
          {t.order.tracking(order.carrier ?? null, order.trackingNumber)}
        </p>
      ) : null}
      {order.refundedAt ? (
        <p className="notice" role="status">
          {t.order.refundedNote}
        </p>
      ) : order.partlyRefundedAmount ? (
        <p className="notice" role="status">
          {t.order.partlyRefundedNote(money(order.partlyRefundedAmount))}
        </p>
      ) : null}
    </section>
  );
}
