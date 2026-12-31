import AxeBuilder from '@axe-core/playwright';
import { expect, test as base, type Page } from '@playwright/test';

const API = `http://localhost:${process.env.DEMO_API_PORT ?? 5099}`;

export const OAK_CHAIR = 'a0000000-0000-4000-8000-000000000001';
export const WALNUT_DESK = 'a0000000-0000-4000-8000-000000000002';

/** Known noise of the development server and of the invalid Stripe key of the demo. */
const EXPECTED = [/^eval\(\)/, /stripe/i, /Largest Contentful Paint/, /status of 40[14]/, /hubs\/|SignalR|WebSocket|hub-token|negotiat/i];

/** Every test starts with an empty shop account, and fails on an error in the console. */
export const test = base.extend<{ clean: void }>({
  clean: [
    async ({ page, request }, use) => {
      await request.post(`${API}/demo/reset`);
      // The payment page of Stripe is not under test, and its absence must not break the checkout.
      await page.route('https://js.stripe.com/**', (route) => route.abort());
      const errors: string[] = [];
      page.on('pageerror', (error) => errors.push(error.message));
      page.on('console', (message) => {
        if (message.type() === 'error' && !EXPECTED.some((known) => known.test(message.text() + message.location().url)))
          errors.push(message.text());
      });
      await use();
      expect(errors).toEqual([]);
    },
    { auto: true },
  ],
});

export { expect };

/** WCAG 2.2 A and AA, as far as a machine can check them. */
export async function expectAccessible(page: Page): Promise<void> {
  // While a page refreshes after an action, React swaps its title; axe must not look in between.
  await expect(page).toHaveTitle(/\S/);
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'])
    .exclude('nextjs-portal')
    .exclude('iframe')
    .analyze();
  expect(
    violations.map(({ id, nodes }) => `${id}: ${nodes.map(({ target }) => target.join(' ')).slice(0, 4).join(' | ')}`),
  ).toEqual([]);
}

export async function signIn(page: Page, returnTo: string): Promise<void> {
  await page.goto(`/login?returnTo=${encodeURIComponent(returnTo)}`);
}

/** Puts an order into the demo account and returns its address. */
export async function placeDemoOrder(page: Page): Promise<string> {
  const response = await page.request.post(`${API}/demo/orders`, {
    data: { items: [{ productId: OAK_CHAIR, quantity: 2 }] },
  });
  return `/orders/${((await response.json()) as { id: string }).id}`;
}
