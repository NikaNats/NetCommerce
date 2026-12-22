import { Field } from '@/components/admin/field';
import type { Product } from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';
import { getShop } from '@/lib/shop/shop.server';

/** Fields shared by "add" and "edit". */
export async function ProductFields({ product }: { product?: Product }) {
  const { t } = await getI18n();

  return (
    <>
      <Field label={t.admin.name} name="name" defaultValue={product?.name} required maxLength={200} />
      <label className="field">
        <span className="field-label">{t.admin.description}</span>
        <textarea
          name="description"
          defaultValue={product?.description}
          required
          maxLength={5000}
          rows={6}
        />
      </label>
      <Field
        label="SKU"
        name="sku"
        defaultValue={product?.sku}
        required
        maxLength={50}
        pattern="[A-Za-z0-9_\-]+"
        title={t.admin.skuHint}
      />
      <Field
        label={product ? t.admin.weightEdit : t.admin.weight}
        name="weightKg"
        type="number"
        min={0}
        step="0.001"
      />
    </>
  );
}

export async function PriceFields({ product }: { product?: Product }) {
  const { t } = await getI18n();

  return (
    <>
      <Field
        label={(await getShop())?.vatRegistered ? t.admin.priceWithVat : t.admin.price}
        name="price"
        type="number"
        min="0.01"
        step="0.01"
        defaultValue={product?.price}
        required
      />
      <Field
        label={t.admin.currency}
        name="currency"
        defaultValue={product?.currency ?? 'GEL'}
        required
        pattern="[A-Za-z]{3}"
        title={t.admin.currencyHint}
      />
    </>
  );
}
