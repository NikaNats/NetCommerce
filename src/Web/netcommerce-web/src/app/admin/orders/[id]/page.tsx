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

import { isCancellable, mapOrderStatus } from '@/lib/orders/order-status';
import { isGuid } from '@/lib/validation/guid';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.order };
}

export default async function AdminOrderPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  if (!isGuid(id)) notFound();
  await requireAdmin(`/admin/orders/${id}`);

  const { t, date } = await getI18n();
  const found = await getShopOrder(id);
  if (!found) notFound();

  const { order, shippingAddress: address } = found;
  const status = mapOrderStatus(order.status);
  const isSent = status === 'Shipped' || status === 'Delivered';

  return (
    <main id="main" className="stack rail">
      <header className="stack">
        <h1 className="heading-major">{order.orderNumber}</h1>
        <p>{t.admin.placed(date(order.createdAt))}</p>
        <StatusPill status={status} />
        {order.cancellationReason ? <p>{t.order.cancelledBecause(order.cancellationReason)}</p> : null}
      </header>

      <section aria-labelledby="customer-heading">
        <h2 id="customer-heading" className="heading-minor">
          {t.admin.sendTo}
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
        {found.notes ? <p>{t.admin.note(found.notes)}</p> : null}
        {found.paymentTransactionId ? (
          <p className="figure">{t.admin.payment(found.paymentTransactionId)}</p>
        ) : null}
      </section>

      <OrderReceipt order={order} />

      {status === 'Paid' ? (
        <section className="panel" aria-labelledby="ship-heading">
          <h2 id="ship-heading" className="heading-minor">
            {t.admin.ship}
          </h2>
          <ActionForm action={shipOrderAction} submit={t.admin.markShipped} hidden={{ id }}>
            <Field label={t.admin.courier} name="carrier" required maxLength={100} />
            <Field label={t.admin.trackingNumber} name="trackingNumber" required maxLength={100} />
          </ActionForm>
        </section>
      ) : null}

      {status === 'Shipped' ? (
        <ActionForm action={deliverOrderAction} submit={t.admin.markDelivered} hidden={{ id }} />
      ) : null}

      {isCancellable(status) ? (
        <section className="panel" aria-labelledby="cancel-heading">
          <h2 id="cancel-heading" className="heading-minor">
            {t.order.cancelSection}
          </h2>
          <p>{t.admin.cancelNote}</p>
          <ActionForm action={cancelOrderAction} submit={t.order.cancel} hidden={{ id }}>
            <Field label={t.admin.customerReason} name="reason" required maxLength={200} />
          </ActionForm>
        </section>
      ) : null}

      {isSent && !order.refundedAt ? (
        <section className="panel" aria-labelledby="refund-heading">
          <h2 id="refund-heading" className="heading-minor">
            {t.admin.refund}
          </h2>
          <p>{t.admin.refundNote}</p>
          <ActionForm action={refundOrderAction} submit={t.admin.refundFull} hidden={{ id }}>
            <Field label={t.admin.reason} name="reason" required maxLength={500} />
            <label>
              <input type="checkbox" name="restock" /> {t.admin.restock}
            </label>
          </ActionForm>
        </section>
      ) : null}
    </main>
  );
}
