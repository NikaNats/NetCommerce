import Link from 'next/link';
import type { Route } from 'next';

import { ProductImage } from '@/components/catalog/product-image';
import { getCardsByIds } from '@/lib/api/catalog.server';
import { getI18n } from '@/lib/i18n/server';
import type { OrderDetails } from '@/lib/orders/orders.server';

/** What was ordered, what it cost and how it travels. Shared by the shopper and the shop. */
export async function OrderReceipt({ order }: { order: OrderDetails }) {
  const { t, money: format } = await getI18n();
  const money = (amount: number) => format(amount, order.currency);
  const items = order.items ?? [];
  // Only for the photos and links: the names and prices are those of the order, and a product
  // that is no longer sold simply has neither.
  const cards = await getCardsByIds(items.map(({ productId }) => productId)).catch(() => []);

  const subtotal = items.reduce((sum, { unitPrice, quantity }) => sum + unitPrice * quantity, 0);
  const discount = Math.round((subtotal + order.shippingAmount - order.totalAmount) * 100) / 100;

  return (
    <section aria-labelledby="receipt-heading">
      <h2 id="receipt-heading" className="text-h4">
        {t.order.items}
      </h2>
      <ul className="mt-2 divide-y divide-line border-b border-line">
        {items.map((item) => {
          const card = cards.find(({ id }) => id === item.productId);
          return (
            <li key={item.productId} className="flex items-center gap-4 py-4">
              <span className="relative size-18 shrink-0 overflow-hidden rounded-md bg-muted">
                <ProductImage src={card?.imageUrl ?? null} alt="" sizes="72px" />
              </span>
              <span className="min-w-0 flex-1">
                {card ? (
                  <Link href={card.href as Route} className="font-medium hover:underline">
                    {item.title}
                  </Link>
                ) : (
                  <span className="font-medium">{item.title}</span>
                )}
                <span className="mt-0.5 block text-secondary text-fg-2 tabular-nums">
                  {item.quantity} × {money(item.unitPrice)}
                </span>
              </span>
              <span className="shrink-0 font-medium tabular-nums">{money(item.unitPrice * item.quantity)}</span>
            </li>
          );
        })}
      </ul>
      <dl className="mt-4 ml-auto grid gap-2 text-secondary sm:max-w-xs">
        <Row label={t.checkout.subtotal} value={money(subtotal)} />
        {discount > 0 ? <Row label={t.checkout.discount} value={`−${money(discount)}`} /> : null}
        <Row label={t.checkout.delivery} value={order.shippingAmount > 0 ? money(order.shippingAmount) : t.checkout.free} />
        <div className="mt-1 flex justify-between gap-4 border-t border-line pt-3 text-lg font-semibold">
          <dt>{t.checkout.total}</dt>
          <dd className="tabular-nums">{money(order.totalAmount)}</dd>
        </div>
        {order.taxAmount ? <Row label={t.checkout.vatPart} value={money(order.taxAmount)} /> : null}
      </dl>
      <div className="mt-4 grid gap-3 empty:hidden">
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

function Row({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex justify-between gap-4 text-fg-2">
      <dt>{label}</dt>
      <dd className="tabular-nums">{value}</dd>
    </div>
  );
}
