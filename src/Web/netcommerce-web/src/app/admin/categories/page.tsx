import type { Metadata } from 'next';

import { createCategoryAction } from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { Field } from '@/components/admin/field';
import { getCategories } from '@/lib/api/catalog.server';
import { requireAdmin } from '@/lib/auth/guards';

export const metadata: Metadata = { title: 'Categories' };

export default async function AdminCategoriesPage() {
  await requireAdmin('/admin/categories');
  const categories = await getCategories();

  return (
    <main id="main" className="stack rail">
      <h1 className="heading-major">Categories</h1>
      <ul>
        {categories.map((category) => (
          <li key={category.id}>{category.name}</li>
        ))}
      </ul>
      <ActionForm action={createCategoryAction} submit="Add category">
        <Field label="Name" name="name" required maxLength={100} />
        <Field label="Description" name="description" required maxLength={500} />
      </ActionForm>
    </main>
  );
}
