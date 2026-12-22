import type { Metadata } from 'next';

import { createCategoryAction } from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { Field } from '@/components/admin/field';
import { getCategories } from '@/lib/api/catalog.server';
import { requireAdmin } from '@/lib/auth/guards';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.categories };
}

export default async function AdminCategoriesPage() {
  await requireAdmin('/admin/categories');
  const { t } = await getI18n();
  const categories = await getCategories();

  return (
    <main id="main" className="stack rail">
      <h1 className="heading-major">{t.admin.categories}</h1>
      <ul>
        {categories.map((category) => (
          <li key={category.id}>{category.name}</li>
        ))}
      </ul>
      <ActionForm action={createCategoryAction} submit={t.admin.addCategory}>
        <Field label={t.admin.name} name="name" required maxLength={100} />
        <Field label={t.admin.description} name="description" required maxLength={500} />
      </ActionForm>
    </main>
  );
}
