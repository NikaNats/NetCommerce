import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { createProductAction } from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { PriceFields, ProductFields } from '@/components/admin/product-fields';
import { getCategories } from '@/lib/api/catalog.server';
import { requireAdmin } from '@/lib/auth/guards';

export const metadata: Metadata = { title: 'Add a product' };

export default async function NewProductPage() {
  await requireAdmin('/admin/products/new');
  const categories = await getCategories();

  return (
    <main id="main" className="stack rail">
      <h1 className="heading-major">Add a product</h1>
      {categories.length === 0 ? (
        <p className="notice">
          A product needs a category.{' '}
          <Link href={'/admin/categories' as Route}>Add a category first</Link>
        </p>
      ) : (
        <>
          <p>It stays a draft until you publish it.</p>
          <ActionForm action={createProductAction} submit="Create draft">
            <ProductFields />
            <PriceFields />
            <label className="field">
              <span className="field-label">Category</span>
              <select name="categoryId" required>
                {categories.map((category) => (
                  <option key={category.id} value={category.id}>
                    {category.name}
                  </option>
                ))}
              </select>
            </label>
          </ActionForm>
        </>
      )}
    </main>
  );
}
