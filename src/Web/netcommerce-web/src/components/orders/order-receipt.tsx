import { getI18n } from '@/lib/i18n/server';
import type { OrderDetails } from '@/lib/orders/orders.server';

/** What was ordered, what it cost and how it travels. Shared by the shopper and the shop. */
export async function OrderReceipt({ order }: { order: OrderDetails }) {
  const { t, money: format } = await getI18n();
  const money = (amount: number) => format(amount, order.currency);

  return (
    <section aria-labelledby="receipt-heading">
      <h2 id="receipt-heading" className="mb-2 text-h4">
        {t.order.items}
      </h2>
      <table className="table">
        <thead>
          <tr>
            <th scope="col">{t.order.product}</th>
            <th scope="col">{t.order.quantity}</th>
            <th scope="col" className="cell-end">
              {t.order.unitPrice}
            </th>
          </tr>
        </thead>
        <tbody>
          {(order.items ?? []).map((item) => (
            <tr key={item.productId}>
              <th scope="row">{item.title}</th>
              <td className="whitespace-nowrap tabular-nums">× {item.quantity}</td>
              <td className="cell-end figure">{money(item.unitPrice)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="mt-4 grid gap-3">
        <p className="font-semibold tabular-nums">
          {t.order.total(money(order.totalAmount), order.shippingAmount > 0 ? money(order.shippingAmount) : null)}
        </p>
        {order.taxAmount ? (
          <p className="text-secondary text-fg-2 tabular-nums">
            {t.checkout.vatPart}: {money(order.taxAmount)}
          </p>
        ) : null}
        {order.trackingNumber ? (
          <p className="notice">{t.order.tracking(order.carrier ?? null, order.trackingNumber)}</p>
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
      </div>
    </section>
  );
}
