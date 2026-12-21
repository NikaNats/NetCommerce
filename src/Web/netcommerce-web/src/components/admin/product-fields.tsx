import { Field } from '@/components/admin/field';
import type { Product } from '@/lib/catalog/products';

/** Fields shared by "add" and "edit". */
export function ProductFields({ product }: { product?: Product }) {
  return (
    <>
      <Field label="Name" name="name" defaultValue={product?.name} required maxLength={200} />
      <label className="field">
        <span className="field-label">Description</span>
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
        title="Letters, numbers, hyphens and underscores"
      />
      <Field
        label={product ? 'Weight in kg (empty: no change)' : 'Weight in kg'}
        name="weightKg"
        type="number"
        min={0}
        step="0.001"
      />
    </>
  );
}

export function PriceFields({ product }: { product?: Product }) {
  return (
    <>
      <Field
        label="Price"
        name="price"
        type="number"
        min="0.01"
        step="0.01"
        defaultValue={product?.price}
        required
      />
      <Field
        label="Currency"
        name="currency"
        defaultValue={product?.currency ?? 'GEL'}
        required
        pattern="[A-Za-z]{3}"
        title="Three-letter currency code"
      />
    </>
  );
}
