import { expect, expectAccessible, placeDemoOrder, signIn, test } from './fixtures';

test('search: suggestions, keyboard, recent words', async ({ page }) => {
  await page.goto('/');
  await page.waitForLoadState('networkidle');
  await page.keyboard.press('Control+k');
  const field = page.getByRole('combobox');
  await expect(field).toBeFocused();
  await expectAccessible(page);

  await field.fill('სანათი');
  await expect(page.getByRole('option', { name: /იატაკის სანათი/ })).toBeVisible();
  await expectAccessible(page);
  await field.press('ArrowDown');
  await expect(page.getByRole('option', { selected: true })).toHaveCount(1);
  await field.press('Enter');
  await expect(page).toHaveURL(/\/products\//);

  await page.waitForLoadState('networkidle');
  await page.keyboard.press('Control+k');
  await expect(page.getByRole('option', { name: 'სანათი', exact: true })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
});

test('catalog: filters live in the address and can be removed one by one', async ({ page }) => {
  await page.goto('/catalog');
  const sidebar = page.getByRole('complementary');
  await sidebar.getByRole('link', { name: 'სახლი' }).click();
  await expect(page).toHaveURL('/catalog/home');
  await sidebar.getByLabel('მინიმალური ფასი').fill('100');
  await sidebar.getByLabel('მაქსიმალური ფასი').fill('400');
  await sidebar.getByRole('button').click();
  await expect(page).toHaveURL('/catalog/home?min=100&max=400');

  await page.getByRole('combobox', { name: 'დალაგება' }).selectOption('price-asc');
  await expect(page).toHaveURL('/catalog/home?min=100&max=400&sort=price-asc');
  await expect(page.locator('main article').first()).toContainText('185');

  await page.getByRole('link', { name: /ფილტრის მოხსნა/ }).click();
  await expect(page).toHaveURL('/catalog/home?sort=price-asc');
  await page.goBack();
  await expect(page).toHaveURL('/catalog/home?min=100&max=400&sort=price-asc');
});

test('an old link with ?categoryId= leads to the page of the category', async ({ page }) => {
  await page.goto('/catalog?categoryId=c0000000-0000-4000-8000-000000000002');
  await expect(page).toHaveURL('/catalog/kitchen');
});

test('cart: add, change, remove, undo, and keep it through sign-in to checkout', async ({ page }) => {
  await page.goto('/products/walnut-desk');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: 'კალათაში დამატება', exact: true }).click();
  const drawer = page.getByRole('dialog');
  await expect(drawer).toContainText('კაკლის საწერი მაგიდა');
  await expectAccessible(page);

  // Three are in stock, so plus stops there.
  const more = drawer.getByRole('button', { name: 'ერთით მეტი' });
  await more.click();
  await more.click();
  await expect(drawer.getByRole('textbox')).toHaveValue('3');
  await expect(more).toBeDisabled();
  await expect(drawer).toContainText(/3.870,00/);

  await drawer.getByRole('button', { name: /^წაშლა/ }).click();
  await expect(drawer).toContainText('ცარიელია');
  await drawer.getByRole('button', { name: 'დაბრუნება' }).click();
  await expect(drawer).toContainText('კაკლის საწერი მაგიდა');

  await drawer.getByRole('link', { name: /შესვლა/ }).click();
  await expect(page).toHaveURL('/checkout');
  await expect(page.locator('main:not([aria-busy])').filter({ visible: true })).toContainText('კაკლის საწერი მაგიდა');
  await expect(page.locator('main:not([aria-busy])').filter({ visible: true })).toContainText(/3.878,00/);
});

test('checkout: checks fields where they are, formats the phone, survives a reload', async ({ page }) => {
  await page.goto('/products/oak-chair');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: 'კალათაში დამატება', exact: true }).click();
  await expect(page.getByRole('dialog')).toBeVisible();
  await signIn(page, '/checkout');

  const submit = page.getByRole('button', { name: /გადახდა/ });
  await expect(submit).toBeEnabled();
  await submit.click();
  await expect(page.locator('#shipping-recipientName')).toBeFocused();
  await expect(page.locator('#shipping-street')).toHaveAttribute('aria-invalid', 'true');
  await expectAccessible(page);

  await page.locator('#shipping-street').fill('რუსთაველის გამზირი 1');
  await expect(page.locator('#shipping-street')).not.toHaveAttribute('aria-invalid', 'true');
  const phone = page.locator('#shipping-phone');
  await phone.fill('12');
  await phone.blur();
  await expect(phone).toHaveAttribute('aria-invalid', 'true');
  await phone.fill('555-123456');
  await phone.blur();
  await expect(phone).toHaveValue('+995 555 12 34 56');

  await page.locator('#checkout-coupon').fill('DEMO10');
  await page.locator('#checkout-coupon').blur();
  await expect(page.locator('main')).toContainText('−42,00');

  await expect(page.locator('main')).toContainText('ბარათის ველი ვერ ჩაიტვირთა');

  await page.reload();
  // While the page is still arriving, a hidden copy of the form may be next to the real one.
  await expect(page.locator('#shipping-street').filter({ visible: true })).toHaveValue('რუსთაველის გამზირი 1');
});

test('an order is cancelled in two steps', async ({ page }) => {
  const order = await placeDemoOrder(page);
  await signIn(page, order);
  await page.waitForLoadState('networkidle');
  // The first one is the <summary>, which only opens the question.
  await page.getByText('შეკვეთის გაუქმება').first().click();
  await expect(page.getByLabel(/მიზეზი/)).toBeFocused();
  await expectAccessible(page);
  await page.getByRole('button', { name: 'დატოვება' }).click();
  await expect(page.getByLabel(/მიზეზი/)).toBeHidden();

  await page.getByText('შეკვეთის გაუქმება').first().click();
  await page.getByRole('button', { name: 'შეკვეთის გაუქმება' }).click();
  await expect(page.locator('main')).toContainText('შეკვეთა გაუქმებულია');
});

test('wishlist and comparison are kept in the browser', async ({ page }) => {
  await page.goto('/products/oak-chair');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: 'რჩეულებში შენახვა' }).click();
  await page.getByRole('button', { name: 'შედარება', exact: true }).click();
  await page.goto('/wishlist');
  await expect(page.locator('main article')).toHaveCount(1);
  await page.goto('/compare');
  await expect(page.getByRole('row', { name: /მასალა/ })).toContainText('მუხა');
});

test('photos open large and change with the arrow keys', async ({ page }) => {
  await page.goto('/products/oak-chair');
  await page.waitForLoadState('networkidle');
  await page.getByRole('button', { name: /გადიდება/ }).first().click();
  const viewer = page.getByRole('dialog');
  await expect(viewer.getByRole('status')).toContainText('1');
  await page.keyboard.press('ArrowRight');
  await expect(viewer.getByRole('status')).toContainText('2');
  await expectAccessible(page);
  await page.keyboard.press('Escape');
  await expect(viewer).toHaveCount(0);
});

test('language and theme are remembered', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('banner').getByRole('button', { name: 'English' }).click();
  await expect(page.locator('html')).toHaveAttribute('lang', 'en');
  await page.getByRole('contentinfo').getByRole('button', { name: 'Dark' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await page.reload();
  await expect(page.locator('body')).toHaveCSS('background-color', 'rgb(25, 25, 25)');
  // The bar of a phone's browser follows.
  await expect(page.locator('meta[name=theme-color]')).toHaveAttribute('content', '#191919');
});
