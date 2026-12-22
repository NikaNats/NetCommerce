'use server';

import { revalidatePath, updateTag } from 'next/cache';
import { redirect } from 'next/navigation';
import type { Route } from 'next';

import * as shop from '@/lib/admin/shop.server';
import { UserError, adminErrorMessage } from '@/lib/api/action-error';
import { requireAdmin } from '@/lib/auth/guards';
import type { Messages } from '@/lib/i18n';
import { getI18n } from '@/lib/i18n/server';
import { isGuid } from '@/lib/validation/guid';

export interface AdminActionState {
  ok: boolean;
  message: string;
}

const text = (form: FormData, name: string) => String(form.get(name) ?? '').trim();

/** Ids go into API paths, so only a real GUID may pass. */
function id(form: FormData, t: Messages, name = 'id'): string {
  const value = text(form, name);
  if (!isGuid(value)) throw new UserError(t.errors.outdatedForm);
  return value;
}

function number(form: FormData, t: Messages, name: keyof Messages['admin']['enterNumber']): number {
  const raw = text(form, name);
  const value = Number(raw);
  if (raw === '' || !Number.isFinite(value)) throw new UserError(t.admin.enterNumber[name]);
  return value;
}

/** Every admin action: check the role, do the work, refresh the pages, report in words. */
async function run(
  done: keyof Messages['admin']['done'],
  work: (t: Messages) => Promise<unknown>,
): Promise<AdminActionState> {
  await requireAdmin();
  const { t } = await getI18n();
  try {
    await work(t);
  } catch (cause) {
    return { ok: false, message: adminErrorMessage(cause, t) };
  }
  updateTag('catalog');
  revalidatePath('/admin', 'layout');
  return { ok: true, message: t.admin.done[done] };
}

/** The rest of the field name is the product id. */
const UNITS_FIELD = 'units:';

type Action = (previous: AdminActionState, form: FormData) => Promise<AdminActionState>;

export const shipOrderAction: Action = async (_previous, form) =>
  run('shipped', (t) =>
    shop.shipOrder(id(form, t), text(form, 'carrier'), text(form, 'trackingNumber')));

export const deliverOrderAction: Action = async (_previous, form) =>
  run('delivered', (t) => shop.deliverOrder(id(form, t)));

export const cancelOrderAction: Action = async (_previous, form) =>
  run('cancelled', (t) =>
    shop.cancelOrder(id(form, t), text(form, 'reason')));

export const refundOrderAction: Action = async (_previous, form) =>
  run('refunded', (t) =>
    shop.refundOrder(id(form, t), text(form, 'reason'), form.get('restock') === 'on'));

export const refundOrderItemsAction: Action = async (_previous, form) =>
  run('partRefundStarted', (t) => {
    const items = [...form.keys()]
      .filter((name) => name.startsWith(UNITS_FIELD))
      .map((name) => {
        const productId = name.slice(UNITS_FIELD.length);
        const quantity = Number(text(form, name));
        if (!isGuid(productId)) throw new UserError(t.errors.outdatedForm);
        if (!Number.isInteger(quantity) || quantity < 0) throw new UserError(t.admin.enterNumber.quantity);
        return { productId, quantity };
      })
      .filter((item) => item.quantity > 0);
    const includeShipping = form.get('includeShipping') === 'on';
    if (items.length === 0 && !includeShipping) throw new UserError(t.admin.chooseRefund);

    return shop.refundOrderItems(id(form, t), {
      refundId: id(form, t, 'refundId'),
      items,
      includeShipping,
      reason: text(form, 'reason'),
      restock: form.get('restock') === 'on',
    });
  });

export const createProductAction: Action = async (_previous, form) => {
  let created = '';
  const result = await run('productCreated', async (t) => {
    const product = await shop.createProduct({
      ...productInput(form, t),
      price: number(form, t, 'price'),
      currency: text(form, 'currency').toUpperCase(),
      categoryId: id(form, t, 'categoryId'),
    });
    created = product.id;
  });
  if (created) redirect(`/admin/products/${created}` as Route);
  return result;
};

export const updateProductAction: Action = async (_previous, form) =>
  run('saved', (t) => shop.updateProduct(id(form, t), productInput(form, t)));

export const updatePriceAction: Action = async (_previous, form) =>
  run('priceChanged', (t) =>
    shop.updateProductPrice(id(form, t), number(form, t, 'price'), text(form, 'currency').toUpperCase()));

export const publishProductAction: Action = async (_previous, form) =>
  run('published', (t) => shop.publishProduct(id(form, t)));

export const archiveProductAction: Action = async (_previous, form) =>
  run('archived', (t) => shop.archiveProduct(id(form, t)));

export const addImageAction: Action = async (_previous, form) =>
  run('imageAdded', (t) => {
    const file = form.get('file');
    if (!(file instanceof File) || file.size === 0) throw new UserError(t.admin.chooseImage);
    return shop.addProductImage(id(form, t), file, number(form, t, 'displayOrder'));
  });

export const createStockAction: Action = async (_previous, form) =>
  run('stockSaved', (t) =>
    shop.createStock(id(form, t), text(form, 'sku'), number(form, t, 'quantity')));

export const changeStockAction: Action = async (_previous, form) =>
  run('stockChanged', (t) =>
    shop.changeStock(id(form, t, 'stockId'), number(form, t, 'quantity'), text(form, 'reason')));

export const createCategoryAction: Action = async (_previous, form) =>
  run('categoryAdded', () => shop.createCategory(text(form, 'name'), text(form, 'description')));

function productInput(form: FormData, t: Messages): shop.ProductInput {
  return {
    name: text(form, 'name'),
    description: text(form, 'description'),
    sku: text(form, 'sku'),
    weightKg: text(form, 'weightKg') === '' ? undefined : number(form, t, 'weightKg'),
  };
}
