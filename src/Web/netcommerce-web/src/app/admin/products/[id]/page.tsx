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
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.admin.product };
}

export default async function AdminProductPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  if (!isGuid(id)) notFound();
  await requireAdmin(`/admin/products/${id}`);

  const { t } = await getI18n();
  const [product, stock] = await Promise.all([getShopProduct(id), getStock(id)]);
  if (!product) notFound();

  return (
    <main id="main" className="container-page container-account page stack">
      <header>
        <h1>{product.name}</h1>
        <p>
          {t.productStatus[product.status] ?? product.status} · {product.categoryName}
        </p>
      </header>

      {product.status === 'Draft' ? (
        <ActionForm action={publishProductAction} submit={t.admin.publish} hidden={{ id }} />
      ) : null}

      <section className="panel" aria-labelledby="stock-heading">
        <h2 id="stock-heading" className="text-h4">
          {t.admin.stock}
        </h2>
        <StockForm product={product} stock={stock} />
      </section>

      <section className="panel" aria-labelledby="price-heading">
        <h2 id="price-heading" className="text-h4">
          {t.admin.price}
        </h2>
        <ActionForm action={updatePriceAction} submit={t.admin.changePrice} hidden={{ id }}>
          <PriceFields product={product} />
        </ActionForm>
      </section>

      <section className="panel" aria-labelledby="images-heading">
        <h2 id="images-heading" className="text-h4">
          {t.admin.images}
        </h2>
        <div className="row">
          {product.images.map((image) => (
            // eslint-disable-next-line @next/next/no-img-element
            <img key={image.id} src={image.url} alt="" width={96} height={96} className="rounded-md bg-muted object-cover" />
          ))}
        </div>
        <ActionForm
          action={addImageAction}
          submit={t.admin.addImage}
          hidden={{ id, displayOrder: String(product.images.length) }}
        >
          <Field
            label={t.admin.imageHint}
            name="file"
            type="file"
            accept="image/jpeg,image/png,image/webp"
            required
          />
        </ActionForm>
      </section>

      <section className="panel" aria-labelledby="details-heading">
        <h2 id="details-heading" className="text-h4">
          {t.admin.details}
        </h2>
        <ActionForm action={updateProductAction} submit={t.admin.saveDetails} hidden={{ id }}>
          <ProductFields product={product} />
        </ActionForm>
      </section>

      {product.status === 'Archived' ? null : (
        <section className="panel" aria-labelledby="archive-heading">
          <h2 id="archive-heading" className="text-h4">
            {t.admin.archive}
          </h2>
          <p>{t.admin.archiveNote}</p>
          <ActionForm action={archiveProductAction} submit={t.admin.archive} hidden={{ id }} />
        </section>
      )}
    </main>
  );
}

async function StockForm({ product, stock }: { product: Product; stock: StockDto | null }) {
  const { t } = await getI18n();
  if (!stock) {
    return (
      <>
        <p>{t.admin.noStock}</p>
        <ActionForm
          action={createStockAction}
          submit={t.admin.saveStock}
          hidden={{ id: product.id, sku: product.sku }}
        >
          <Field label={t.product.quantity} name="quantity" type="number" min={0} step={1} required />
        </ActionForm>
      </>
    );
  }

  return (
    <>
      <p className="figure">
        {t.admin.stockLevel(stock.availableQuantity, stock.reservedQuantity)}
      </p>
      <ActionForm action={changeStockAction} submit={t.admin.changeStock} hidden={{ stockId: stock.id }}>
        <Field label={t.admin.stockDelta} name="quantity" type="number" step={1} required />
        <Field label={t.admin.reason} name="reason" required maxLength={200} placeholder={t.admin.stockReasonExample} />
      </ActionForm>
    </>
  );
}
