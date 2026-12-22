import { expect, it, vi } from 'vitest';

vi.mock('@/lib/api/catalog.server', () => ({ getStockByProductId: vi.fn() }));
vi.mock('@/lib/i18n/server', async () => {
  const { createI18n } = await import('@/lib/i18n');
  return { getI18n: async () => createI18n('en') };
});
vi.mock('@/components/catalog/add-to-cart-form', () => ({ AddToCartForm: () => null }));

import { productMetadata } from '@/components/catalog/product-page';

it('names one address for a product, whichever address it was opened at', async () => {
  const product = { id: 'b3f0c0de-0000-4000-8000-000000000001', slug: 'oak-desk', name: 'Oak desk' };
  const metadata = await productMetadata(async () => product as never);
  expect(metadata.alternates?.canonical).toBe('/products/oak-desk');
});
