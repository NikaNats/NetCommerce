import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('@/lib/api/client.server', () => ({ apiFetch: vi.fn() }));

import { apiFetch } from '@/lib/api/client.server';

const SHOP = { vatRegistered: false, deliveryCountries: ['GE'], retentionYears: 3, seller: {} };

/** A fresh module per test: the settings are remembered in it. */
async function load() {
  vi.resetModules();
  return (await import('@/lib/shop/shop.server')).getShop;
}

describe('shop settings', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.mocked(apiFetch).mockReset();
    vi.spyOn(console, 'error').mockImplementation(() => {});
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('are read once a minute, not on every page', async () => {
    const getShop = await load();
    vi.mocked(apiFetch).mockResolvedValue(SHOP);
    await getShop();
    await getShop();
    expect(apiFetch).toHaveBeenCalledTimes(1);

    vi.advanceTimersByTime(61_000);
    await getShop();
    expect(apiFetch).toHaveBeenCalledTimes(2);
  });

  it('outlive an API outage', async () => {
    const getShop = await load();
    vi.mocked(apiFetch).mockResolvedValueOnce(SHOP).mockRejectedValue(new Error('down'));
    await getShop();
    vi.advanceTimersByTime(61_000);
    expect(await getShop()).toEqual(SHOP);
  });

  it('are unknown, not guessed, when the API never answered', async () => {
    const getShop = await load();
    vi.mocked(apiFetch).mockRejectedValue(new Error('down'));
    expect(await getShop()).toBeNull();
  });
});
