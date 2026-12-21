import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import {
  cancelOrderAction,
  deliverOrderAction,
  refundOrderAction,
  shipOrderAction,
} from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { Field } from '@/components/admin/field';
import { OrderReceipt } from '@/components/orders/order-receipt';
import { StatusPill } from '@/components/status-pill';
import { getShopOrder } from '@/lib/admin/shop.server';
import { requireAdmin } from '@/lib/auth/guards';
import { formatInstant } from '@/lib/format/date';
import { isCancellable, mapOrderStatus } from '@/lib/orders/order-status';
import { isGuid } from '@/lib/validation/guid';

export const metadata: Metadata = { title: 'Order' };

export default async function AdminOrderPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  if (!isGuid(id)) notFound();
  await requireAdmin(`/admin/orders/${id}`);

  const found = await getShopOrder(id);
  if (!found) notFound();

  const { order, shippingAddress: address } = found;
  const status = mapOrderStatus(order.status);
  const isSent = status === 'Shipped' || status === 'Delivered';

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">{order.orderNumber}</h1>
        <p>Placed {formatInstant(order.createdAt)}</p>
        <StatusPill status={status} />
        {order.cancellationReason ? <p>Cancelled: {order.cancellationReason}</p> : null}
      </header>

      <section aria-labelledby="customer-heading">
        <h2 id="customer-heading" className="heading-minor">
          Send to
        </h2>
        <address>
          {address.recipientName}
          <br />
          {address.street}
          <br />
          {address.city}, {address.state} {address.postalCode}, {address.country}
          <br />
          {address.phoneNumber}
          <br />
          {found.customerEmail}
        </address>
        {found.notes ? <p>Note: {found.notes}</p> : null}
        {found.paymentTransactionId ? (
          <p className="figure">Payment {found.paymentTransactionId}</p>
        ) : null}
      </section>

      <OrderReceipt order={order} />

      {status === 'Paid' ? (
        <section className="panel" aria-labelledby="ship-heading">
          <h2 id="ship-heading" className="heading-minor">
            Ship
          </h2>
          <ActionForm action={shipOrderAction} submit="Mark as shipped" hidden={{ id }}>
            <Field label="Courier" name="carrier" required maxLength={100} />
            <Field label="Tracking number" name="trackingNumber" required maxLength={100} />
          </ActionForm>
        </section>
      ) : null}

      {status === 'Shipped' ? (
        <ActionForm action={deliverOrderAction} submit="Mark as delivered" hidden={{ id }} />
      ) : null}

      {isCancellable(status) ? (
        <section className="panel" aria-labelledby="cancel-heading">
          <h2 id="cancel-heading" className="heading-minor">
            Cancel
          </h2>
          <p>Use this when you cannot send the order. A payment already taken is refunded in full.</p>
          <ActionForm action={cancelOrderAction} submit="Cancel order" hidden={{ id }}>
            <Field label="Reason (the customer sees it)" name="reason" required maxLength={200} />
          </ActionForm>
        </section>
      ) : null}

      {isSent && !order.refundedAt ? (
        <section className="panel" aria-labelledby="refund-heading">
          <h2 id="refund-heading" className="heading-minor">
            Refund a return
          </h2>
          <p>Returns the full amount to the customer’s card. This cannot be undone.</p>
          <ActionForm action={refundOrderAction} submit="Refund in full" hidden={{ id }}>
            <Field label="Reason" name="reason" required maxLength={500} />
            <label>
              <input type="checkbox" name="restock" /> Put the items back in stock
            </label>
          </ActionForm>
        </section>
      ) : null}
    </main>
  );
}
