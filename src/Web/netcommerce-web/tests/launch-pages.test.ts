import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('@/lib/api/catalog.server', () => ({ searchProducts: vi.fn(), getCategories: vi.fn() }));

import robots from '@/app/robots';
import sitemap from '@/app/sitemap';
import { getCategories, searchProducts } from '@/lib/api/catalog.server';
import { firstParam, pageNumber } from '@/lib/navigation/search-params';
import { shopDetails } from '@/lib/shop/details';

const page = (slug: string, hasNextPage: boolean) =>
  ({ items: [{ id: '1', slug }], pagination: { hasNextPage } }) as never;

beforeEach(() => {
  vi.resetAllMocks();
  vi.mocked(getCategories).mockResolvedValue([
    { id: '1', slug: 'home', isActive: true, displayOrder: 1 },
    { id: '2', slug: 'hidden', isActive: false, displayOrder: 2 },
  ] as never);
});

describe('sitemap', () => {
  it('lists the legal pages, the active categories and the products of every catalog page', async () => {
    vi.mocked(searchProducts).mockResolvedValueOnce(page('desk', true)).mockResolvedValueOnce(page('lamp', false));

    const paths = (await sitemap()).map((entry) => new URL(entry.url).pathname);

    expect(paths).toEqual([
      '/', '/catalog', '/legal/terms', '/legal/returns', '/legal/privacy', '/catalog/home', '/products/desk', '/products/lamp',
    ]);
  });

  it('fails when the catalog is down, instead of dropping every product', async () => {
    vi.mocked(searchProducts).mockRejectedValue(new Error('down'));
    await expect(sitemap()).rejects.toThrow('down');
  });
});

it('keeps crawlers out of accounts and administration', () => {
  const [rule] = robots().rules as { disallow: string[] }[];
  expect(rule!.disallow).toEqual(expect.arrayContaining(['/orders', '/admin', '/checkout']));
});

describe('query string', () => {
  it('uses page 1 for anything that is not a positive number', () => {
    expect([undefined, 'x', '0', '-3', '2.9', ['4', '5']].map(pageNumber)).toEqual([1, 1, 1, 1, 2, 4]);
  });

  it('takes the first of repeated values', () => {
    expect(firstParam(['a', 'b'])).toBe('a');
  });
});

it('shows a missing seller detail instead of inventing one', () => {
  const shop = shopDetails(
    {
      vatRegistered: false,
      deliveryCountries: ['GE', 'AM'],
      retentionYears: 3,
      seller: { legalName: '', identificationNumber: '404', address: '', email: 'help@shop.test', phone: '' },
    },
    (code) => code.toLowerCase(),
  );
  expect(shop.email).toBe('help@shop.test');
  expect(shop.legalName).toBe('[legalName is not set]');
  expect(shop.deliveryCountries).toBe('ge, am');
});
