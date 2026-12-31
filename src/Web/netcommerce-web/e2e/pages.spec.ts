import { expect, expectAccessible, OAK_CHAIR, placeDemoOrder, signIn, test, WALNUT_DESK } from './fixtures';

const PUBLIC = [
  '/', '/catalog', '/catalog/home?view=list&max=500', '/catalog?q=zzzz', '/products/walnut-desk', '/products/wall-clock',
  '/basket', '/wishlist', '/compare', '/legal/returns', '/no-such-page',
];

for (const theme of ['light', 'dark']) {
  test(`public pages are accessible and fit the screen, ${theme}`, async ({ page, context, baseURL }) => {
    test.setTimeout(120_000);
    await context.addCookies([{ name: 'nc_theme', value: theme, url: baseURL! }]);
    await context.addInitScript(
      ([a, b]) => {
        localStorage.setItem('nc_wishlist', JSON.stringify([a, b]));
        localStorage.setItem('nc_compare', JSON.stringify([a, b]));
      },
      [OAK_CHAIR, WALNUT_DESK],
    );
    for (const path of PUBLIC) {
      await test.step(path, async () => {
        await page.goto(path);
        // While the page is still arriving, its heading is there but hidden.
        await expect(page.locator('main h1').filter({ visible: true })).toHaveCount(1);
        await expect(page.locator('main [aria-busy="true"], main .skeleton')).toHaveCount(0);
        await expectAccessible(page);
        const width = page.viewportSize()!.width;
        expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
      });
    }
  });
}

test('account pages are accessible and fit the screen', async ({ page }) => {
  test.setTimeout(90_000);
  const order = await placeDemoOrder(page);
  await page.goto('/products/oak-chair');
  await page.locator('main').getByRole('button', { name: 'კალათაში დამატება', exact: true }).first().click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await signIn(page, '/checkout');
  for (const path of ['/checkout', '/basket', '/orders', order, `${order}?placed=1`]) {
    await test.step(path, async () => {
      await page.goto(path);
      // While the page is still arriving, its heading is there but hidden.
      await expect(page.locator('main h1').filter({ visible: true })).toHaveCount(1);
      await expectAccessible(page);
      const width = page.viewportSize()!.width;
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    });
  }
});
