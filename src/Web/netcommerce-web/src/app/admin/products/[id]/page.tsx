import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import {
  addImageAction,
  archiveProductAction,
  changeStockAction,
  createStockAction,
  publishProductAction,
  updatePriceAction,
  updateProductAction,
} from '@/app/admin/actions';
import { ActionForm } from '@/components/admin/action-form';
import { Field } from '@/components/admin/field';
import { PriceFields, ProductFields } from '@/components/admin/product-fields';
import { getShopProduct, getStock } from '@/lib/admin/shop.server';
import { requireAdmin } from '@/lib/auth/guards';
import type { StockDto } from '@/lib/inventory/stock';
import type { Product } from '@/lib/catalog/products';
import { isGuid } from '@/lib/validation/guid';

export const metadata: Metadata = { title: 'Product' };

export default async function AdminProductPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  if (!isGuid(id)) notFound();
  await requireAdmin(`/admin/products/${id}`);

  const [product, stock] = await Promise.all([getShopProduct(id), getStock(id)]);
  if (!product) notFound();

  return (
    <main id="main" className="stack rail">
      <header>
        <h1 className="heading-major">{product.name}</h1>
        <p>
          {product.status} · {product.categoryName}
        </p>
      </header>

      {product.status === 'Draft' ? (
        <ActionForm action={publishProductAction} submit="Publish" hidden={{ id }} />
      ) : null}

      <section className="panel" aria-labelledby="stock-heading">
        <h2 id="stock-heading" className="heading-minor">
          Stock
        </h2>
        <StockForm product={product} stock={stock} />
      </section>

      <section className="panel" aria-labelledby="price-heading">
        <h2 id="price-heading" className="heading-minor">
          Price
        </h2>
        <ActionForm action={updatePriceAction} submit="Change price" hidden={{ id }}>
          <PriceFields product={product} />
        </ActionForm>
      </section>

      <section className="panel" aria-labelledby="images-heading">
        <h2 id="images-heading" className="heading-minor">
          Images
        </h2>
        <div className="row">
          {product.images.map((image) => (
            // eslint-disable-next-line @next/next/no-img-element
            <img key={image.id} src={image.url} alt="" width={96} height={96} />
          ))}
        </div>
        <ActionForm
          action={addImageAction}
          submit="Add image"
          hidden={{ id, displayOrder: String(product.images.length) }}
        >
          <Field
            label="JPEG, PNG or WebP, up to 10 MB"
            name="file"
            type="file"
            accept="image/jpeg,image/png,image/webp"
            required
          />
        </ActionForm>
      </section>

      <section className="panel" aria-labelledby="details-heading">
        <h2 id="details-heading" className="heading-minor">
          Details
        </h2>
        <ActionForm action={updateProductAction} submit="Save details" hidden={{ id }}>
          <ProductFields product={product} />
        </ActionForm>
      </section>

      {product.status === 'Archived' ? null : (
        <section className="panel" aria-labelledby="archive-heading">
          <h2 id="archive-heading" className="heading-minor">
            Archive
          </h2>
          <p>Removes the product from the shop for good. It cannot be published again.</p>
          <ActionForm action={archiveProductAction} submit="Archive" hidden={{ id }} />
        </section>
      )}
    </main>
  );
}

function StockForm({ product, stock }: { product: Product; stock: StockDto | null }) {
  if (!stock) {
    return (
      <>
        <p>No stock is recorded yet, so orders for this product will fail.</p>
        <ActionForm
          action={createStockAction}
          submit="Save stock"
          hidden={{ id: product.id, sku: product.sku }}
        >
          <Field label="Quantity" name="quantity" type="number" min={0} step={1} required />
        </ActionForm>
      </>
    );
  }

  return (
    <>
      <p className="figure">
        {stock.availableQuantity} available, {stock.reservedQuantity} reserved
      </p>
      <ActionForm action={changeStockAction} submit="Change stock" hidden={{ stockId: stock.id }}>
        <Field label="Add or remove (for example 10 or -2)" name="quantity" type="number" step={1} required />
        <Field label="Reason" name="reason" required maxLength={200} placeholder="New delivery" />
      </ActionForm>
    </>
  );
}
