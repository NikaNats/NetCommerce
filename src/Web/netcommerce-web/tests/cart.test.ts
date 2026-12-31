import { beforeEach, describe, expect, it, vi } from 'vitest';

const jar = new Map<string, string>();
vi.mock('next/headers', () => ({
  cookies: async () => ({
    get: (name: string) => (jar.has(name) ? { value: jar.get(name)! } : undefined),
    set: (name: string, value: string) => void jar.set(name, value),
    delete: (name: string) => void jar.delete(name),
  }),
}));
vi.mock('@/lib/auth/server-session', () => ({ getSession: vi.fn() }));
vi.mock('@/lib/api/catalog.server', () => ({
  addBasketItem: vi.fn(),
  getBasket: vi.fn(),
  getProductById: vi.fn(),
  getStockByProductIds: vi.fn(),
  removeBasketItem: vi.fn(),
  updateBasketItemQuantity: vi.fn(),
}));

import { addBasketItem, getProductById, getStockByProductIds } from '@/lib/api/catalog.server';
import { ApiError } from '@/lib/api/client.server';
import { blocksOrder } from '@/lib/cart/cart';
import { addToCart, CartFullError, mergeGuestCart, readCart, setCartQuantity } from '@/lib/cart/cart.server';
import { GUEST_CART_COOKIE, MAX_GUEST_LINES, parseGuestCart, serializeGuestCart } from '@/lib/cart/guest-cart';

const id = (n: number) => `a0000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const product = (n: number, price: number, status = 'Published') =>
  ({ id: id(n), name: `Product ${n}`, sku: `P-${n}`, price, currency: 'GEL', status, images: [], attributes: [] }) as never;
const stock = (n: number, availableQuantity: number) =>
  [id(n), { productId: id(n), availableQuantity, isLowStock: false }] as never;
const saved = () => parseGuestCart(jar.get(GUEST_CART_COOKIE));
const save = (...lines: [number, number, number][]) =>
  jar.set(GUEST_CART_COOKIE, JSON.stringify(lines.map(([n, quantity, price]) => [id(n), quantity, price])));

beforeEach(() => {
  vi.resetAllMocks();
  vi.spyOn(console, 'error').mockImplementation(() => {});
  jar.clear();
  vi.mocked(getStockByProductIds).mockResolvedValue(new Map());
});

describe('the cookie of a visitor', () => {
  it('is read line by line, because the visitor can edit it', () => {
    const good = [id(1), 2, 10];
    const edited = JSON.stringify([good, [id(2), -1, 10], [id(3), 1.5, 10], ['x', 1, 10], [id(4), 1, 'free'], null]);
    expect(parseGuestCart(edited)).toEqual([{ productId: id(1), quantity: 2, price: 10 }]);
    expect(parseGuestCart('{')).toEqual([]);
  });

  it('fits into a cookie when it is full', () => {
    const full = Array.from({ length: MAX_GUEST_LINES }, (_, n) => ({ productId: id(n), quantity: 99, price: 12345.67 }));
    expect(encodeURIComponent(serializeGuestCart(full)).length).toBeLessThan(4096);
  });
});

describe('the cart of a visitor', () => {
  it('adds up the same product and takes the price from the catalog', async () => {
    vi.mocked(getProductById).mockResolvedValue(product(1, 25));
    await addToCart(id(1), 1);
    await addToCart(id(1), 2);
    expect(saved()).toEqual([{ productId: id(1), quantity: 3, price: 25 }]);
  });

  it('refuses a product that is not for sale, and one too many', async () => {
    vi.mocked(getProductById).mockResolvedValue(product(1, 25, 'Draft'));
    await expect(addToCart(id(1), 1)).rejects.toMatchObject({ status: 404 });

    save(...Array.from({ length: MAX_GUEST_LINES }, (_, n): [number, number, number] => [n + 100, 1, 1]));
    vi.mocked(getProductById).mockResolvedValue(product(1, 25));
    await expect(addToCart(id(1), 1)).rejects.toBeInstanceOf(CartFullError);
  });

  it('says what changed since a product was added', async () => {
    save([1, 1, 10], [2, 5, 20], [3, 1, 30], [4, 1, 40]);
    const now: Record<string, never> = { [id(1)]: product(1, 12), [id(2)]: product(2, 20), [id(3)]: product(3, 30), [id(4)]: product(4, 40) };
    vi.mocked(getProductById).mockImplementation(async (wanted) => now[wanted] ?? null);
    vi.mocked(getStockByProductIds).mockResolvedValue(new Map([stock(2, 3), stock(3, 0), stock(4, 9)]));

    const cart = await readCart();
    expect(cart.lines.map(({ issue }) => issue)).toEqual(['price-changed', 'not-enough', 'sold-out', null]);
    expect(cart.lines[0]).toMatchObject({ price: 10, currentPrice: 12 });
    expect(blocksOrder(cart)).toBe(true);

    await setCartQuantity(id(1), 1);
    expect(saved()[0]).toMatchObject({ price: 12 });
  });

  it('does not look empty while the catalog is down', async () => {
    save([1, 1, 10]);
    vi.mocked(getProductById).mockRejectedValue(new Error('down'));
    await expect(readCart()).rejects.toThrow();
  });
});

it('moves into the account at sign-in, and keeps what could not be moved', async () => {
  save([1, 2, 10], [2, 1, 10], [3, 1, 10]);
  vi.mocked(addBasketItem).mockImplementation(async ({ productId }) => {
    if (productId === id(2)) throw new ApiError('gone', 404, 'x');
    if (productId === id(3)) throw new ApiError('busy', 503, 'x');
    return {} as never;
  });
  await mergeGuestCart();
  expect(addBasketItem).toHaveBeenCalledWith({ productId: id(1), quantity: 2 }, expect.any(String));
  expect(saved().map(({ productId }) => productId)).toEqual([id(3)]);
});
