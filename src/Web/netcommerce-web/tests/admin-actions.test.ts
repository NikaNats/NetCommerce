import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('@/lib/auth/guards', () => ({ requireAdmin: vi.fn() }));
vi.mock('@/lib/admin/shop.server', () => ({
  shipOrder: vi.fn(),
  refundOrder: vi.fn(),
  createProduct: vi.fn(),
  addProductImage: vi.fn(),
}));
vi.mock('next/headers', () => ({ cookies: async () => ({ get: () => ({ value: 'en' }) }) }));
vi.mock('next/cache', () => ({ updateTag: vi.fn(), revalidatePath: vi.fn() }));
vi.mock('next/navigation', () => ({
  redirect: vi.fn((to: string) => {
    throw new Error(`redirect:${to}`);
  }),
}));

import {
  addImageAction,
  createProductAction,
  refundOrderAction,
  shipOrderAction,
} from '@/app/admin/actions';
import * as shop from '@/lib/admin/shop.server';
import { ApiError } from '@/lib/api/client.server';
import { en } from '@/lib/i18n/messages/en';
import { requireAdmin } from '@/lib/auth/guards';
import { isCancellable } from '@/lib/orders/order-status';

const ID = '3f2504e0-4f89-41d3-9a0c-0305e82c3301';
const START = { ok: false, message: '' };

function form(fields: Record<string, string>): FormData {
  const data = new FormData();
  for (const [name, value] of Object.entries(fields)) data.set(name, value);
  return data;
}

beforeEach(() => vi.resetAllMocks());

it('does not offer cancelling while a payment dispute holds the order', () => {
  expect(isCancellable('OnHold')).toBe(false);
  expect(isCancellable('Paid')).toBe(true);
});

describe('admin actions', () => {
  it('stop before any work when the visitor is not an admin', async () => {
    vi.mocked(requireAdmin).mockRejectedValue(new Error('not found'));

    await expect(shipOrderAction(START, form({ id: ID }))).rejects.toThrow('not found');
    expect(shop.shipOrder).not.toHaveBeenCalled();
  });

  it('ship an order with trimmed values', async () => {
    const state = await shipOrderAction(START, form({ id: ID, carrier: ' DHL ', trackingNumber: ' 42 ' }));

    expect(state.ok).toBe(true);
    expect(shop.shipOrder).toHaveBeenCalledWith(ID, 'DHL', '42');
  });

  it('refuse an id that is not a GUID, because it becomes part of an API path', async () => {
    const state = await shipOrderAction(START, form({ id: '../products', carrier: 'DHL', trackingNumber: '1' }));

    expect(state.ok).toBe(false);
    expect(shop.shipOrder).not.toHaveBeenCalled();
  });

  it('show the reason the server gives', async () => {
    vi.mocked(shop.refundOrder).mockRejectedValue(
      new ApiError('failed', 409, 'c1', { detail: 'The order has not been shipped.' }),
    );

    const state = await refundOrderAction(START, form({ id: ID, reason: 'Return', restock: 'on' }));

    expect(state).toEqual({ ok: false, message: 'Not done. The server answered: The order has not been shipped.' });
    expect(shop.refundOrder).toHaveBeenCalledWith(ID, 'Return', true);
  });

  it('open the new product after creating it', async () => {
    vi.mocked(shop.createProduct).mockResolvedValue({ id: ID });
    const product = { name: 'Desk', description: 'Oak', sku: 'D-1', price: '10.50', currency: 'gel', categoryId: ID };

    await expect(createProductAction(START, form(product))).rejects.toThrow(`redirect:/admin/products/${ID}`);
    expect(shop.createProduct).toHaveBeenCalledWith({
      name: 'Desk',
      description: 'Oak',
      sku: 'D-1',
      weightKg: undefined,
      price: 10.5,
      currency: 'GEL',
      categoryId: ID,
    });
  });

  it('do not upload an empty image field', async () => {
    const state = await addImageAction(START, form({ id: ID, displayOrder: '0' }));

    expect(state.message).toBe(en.admin.chooseImage);
    expect(shop.addProductImage).not.toHaveBeenCalled();
  });
});
