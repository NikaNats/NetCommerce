'use server';

import { revalidatePath, updateTag } from 'next/cache';
import { redirect } from 'next/navigation';
import type { Route } from 'next';

import * as shop from '@/lib/admin/shop.server';
import { problemMessage } from '@/lib/api/action-error';
import { requireAdmin } from '@/lib/auth/guards';
import { isGuid } from '@/lib/validation/guid';

export interface AdminActionState {
  ok: boolean;
  message: string;
}

const text = (form: FormData, name: string) => String(form.get(name) ?? '').trim();

/** Ids go into API paths, so only a real GUID may pass. */
function id(form: FormData, name = 'id'): string {
  const value = text(form, name);
  if (!isGuid(value)) throw new Error('This form is out of date. Reload the page.');
  return value;
}

function number(form: FormData, name: string): number {
  const raw = text(form, name);
  const value = Number(raw);
  if (raw === '' || !Number.isFinite(value)) throw new Error(`Enter a number for ${name}.`);
  return value;
}

/** Every admin action: check the role, do the work, refresh the pages, report in words. */
async function run(done: string, work: () => Promise<unknown>): Promise<AdminActionState> {
  await requireAdmin();
  try {
    await work();
  } catch (cause) {
    return { ok: false, message: problemMessage(cause) };
  }
  updateTag('catalog');
  revalidatePath('/admin', 'layout');
  return { ok: true, message: done };
}

type Action = (previous: AdminActionState, form: FormData) => Promise<AdminActionState>;

export const shipOrderAction: Action = async (_previous, form) =>
  run('Marked as shipped. The customer gets an email.', () =>
    shop.shipOrder(id(form), text(form, 'carrier'), text(form, 'trackingNumber')));

export const deliverOrderAction: Action = async (_previous, form) =>
  run('Marked as delivered.', () => shop.deliverOrder(id(form)));

export const cancelOrderAction: Action = async (_previous, form) =>
  run('Cancelled. A payment already taken is refunded.', () =>
    shop.cancelOrder(id(form), text(form, 'reason')));

export const refundOrderAction: Action = async (_previous, form) =>
  run('Refunded in full.', () =>
    shop.refundOrder(id(form), text(form, 'reason'), form.get('restock') === 'on'));

export const createProductAction: Action = async (_previous, form) => {
  let created = '';
  const result = await run('Product created.', async () => {
    const product = await shop.createProduct({
      ...productInput(form),
      price: number(form, 'price'),
      currency: text(form, 'currency').toUpperCase(),
      categoryId: id(form, 'categoryId'),
    });
    created = product.id;
  });
  if (created) redirect(`/admin/products/${created}` as Route);
  return result;
};

export const updateProductAction: Action = async (_previous, form) =>
  run('Saved.', () => shop.updateProduct(id(form), productInput(form)));

export const updatePriceAction: Action = async (_previous, form) =>
  run('Price changed.', () =>
    shop.updateProductPrice(id(form), number(form, 'price'), text(form, 'currency').toUpperCase()));

export const publishProductAction: Action = async (_previous, form) =>
  run('Published. Shoppers can see it now.', () => shop.publishProduct(id(form)));

export const archiveProductAction: Action = async (_previous, form) =>
  run('Archived. Shoppers no longer see it.', () => shop.archiveProduct(id(form)));

export const addImageAction: Action = async (_previous, form) =>
  run('Image added.', () => {
    const file = form.get('file');
    if (!(file instanceof File) || file.size === 0) throw new Error('Choose an image first.');
    return shop.addProductImage(id(form), file, number(form, 'displayOrder'));
  });

export const createStockAction: Action = async (_previous, form) =>
  run('Stock saved.', () =>
    shop.createStock(id(form), text(form, 'sku'), number(form, 'quantity')));

export const changeStockAction: Action = async (_previous, form) =>
  run('Stock changed.', () =>
    shop.changeStock(id(form, 'stockId'), number(form, 'quantity'), text(form, 'reason')));

export const createCategoryAction: Action = async (_previous, form) =>
  run('Category added.', () => shop.createCategory(text(form, 'name'), text(form, 'description')));

function productInput(form: FormData): shop.ProductInput {
  return {
    name: text(form, 'name'),
    description: text(form, 'description'),
    sku: text(form, 'sku'),
    weightKg: text(form, 'weightKg') === '' ? undefined : number(form, 'weightKg'),
  };
}
