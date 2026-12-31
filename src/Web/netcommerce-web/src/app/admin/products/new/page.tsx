import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

import { createProductAction } from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { PriceFields, ProductFields } from '@/components/admin/product-fields';
import { getCategories } from '@/lib/api/catalog.server';
import { requireAdmin } from '@/lib/auth/guards';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.addProduct };
}

export default async function NewProductPage() {
  await requireAdmin('/admin/products/new');
  const { t } = await getI18n();
  const categories = await getCategories();

  return (
    <main id="main" className="container-page container-account page stack">
      <h1>{t.admin.addProduct}</h1>
      {categories.length === 0 ? (
        <p className="notice">
          {t.admin.needsCategory}{' '}
          <Link className="link" href={'/admin/categories' as Route}>{t.admin.addCategoryFirst}</Link>
        </p>
      ) : (
        <>
          <p>{t.admin.draftNote}</p>
          <ActionForm action={createProductAction} submit={t.admin.createDraft}>
            <ProductFields />
            <PriceFields />
            <label className="field">
              <span className="field-label">{t.catalog.category}</span>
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
