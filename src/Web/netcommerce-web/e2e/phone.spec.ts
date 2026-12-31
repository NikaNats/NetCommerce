import { expect, expectAccessible, test } from './fixtures';

test('the filter sheet counts what is left before applying', async ({ page }) => {
  await page.goto('/catalog');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: /ფილტრ/ }).click();
  const sheet = page.getByRole('dialog');
  await sheet.getByLabel('მაქსიმალური ფასი').fill('100');
  await expect(sheet.getByRole('button', { name: /აჩვენე \d+ პროდუქტი/ })).toBeVisible();
  await expectAccessible(page);
  await sheet.getByRole('button', { name: /აჩვენე/ }).click();
  await expect(page).toHaveURL('/catalog?max=100');
  await expect(sheet).toHaveCount(0);
});

test('the buy bar replaces the bottom menu and does not cover it', async ({ page }) => {
  await page.goto('/products/oak-chair');
  await page.waitForLoadState('networkidle');
  await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  const bar = page.locator('[data-sticky-buy]');
  await expect(bar).toBeVisible();
  const [box, screen] = [(await bar.boundingBox())!, page.viewportSize()!];
  expect(Math.round(box.y + box.height)).toBe(screen.height);
  await bar.getByRole('button').click();
  await expect(page.getByRole('dialog')).toContainText('მუხის სკამი');
});

test('the menu leads to a category', async ({ page }) => {
  await page.goto('/');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: 'მენიუ', exact: true }).click();
  const menu = page.getByRole('dialog');
  await expectAccessible(page);
  await menu.getByRole('link', { name: 'აუდიო' }).click();
  await expect(page).toHaveURL('/catalog/audio');
  await expect(menu).toHaveCount(0);
});
