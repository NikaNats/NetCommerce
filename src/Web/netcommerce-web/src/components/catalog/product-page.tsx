import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import { getStockByProductId } from '@/lib/api/catalog.server';
import { isPublished, primaryImage, productHref, type Product } from '@/lib/catalog/products';
import { canPurchaseStock } from '@/lib/inventory/stock';

import { AddToCartForm } from '@/components/catalog/add-to-cart-form';
import { StockBadge } from '@/components/catalog/stock-badge';
import { getI18n } from '@/lib/i18n/server';
import { getShop } from '@/lib/shop/shop.server';

/**
 * The product page, shared by its two addresses: /products/{slug} and
 * /products/id/{id}. The routes differ only in how they look the product up.
 *
 * A loader returns null for a genuine 404 and throws for everything else. Keep the
 * two apart: a 404 tells a shopper the item does not exist, which is false when the
 * truth is that the catalog service is unreachable.
 */
type ProductLoader = () => Promise<Product | null>;

export async function productMetadata(load: ProductLoader): Promise<Metadata> {
  const { t } = await getI18n();
  try {
    const product = await load();
    if (!product) return { title: t.notFound.short };

    return {
      // Prefer the server's own SEO fields; fall back to the name so a product
      // is never published with an empty <title>.
      title: product.seoTitle || product.name,
      description: product.seoDescription || product.description || undefined,
      // Both addresses of a product name the same one, so search engines count them as one page.
      alternates: { canonical: productHref(product) },
    };
  } catch {
    // Must match the outage notice in the body, so not "Not found".
    return { title: t.product.unavailableTitle, robots: { index: false } };
  }
}

export async function renderProductPage(load: ProductLoader) {
  let product: Product | null;

  try {
    product = await load();
  } catch (cause) {
    console.error('[catalog] product could not be read', cause);
    return <CatalogUnavailable />;
  }

  if (!product) notFound();

  return <ProductDetail product={product} />;
}

async function CatalogUnavailable() {
  const { t } = await getI18n();

  return (
    <main id="main" className="stack rail">
      <nav className="crumbs field-label" aria-label={t.product.breadcrumb}>
        <a href="/catalog">{t.catalog.title}</a>
      </nav>
      <section className="notice" role="alert">
        <strong>{t.product.unavailable}</strong>
        <p style={{ margin: 0 }}>
          {t.product.unavailableBody}
        </p>

        <div style={{ marginTop: '1rem' }}>
          <a className="btn" href="/catalog">
            {t.product.backToCatalog}
          </a>
        </div>
      </section>
    </main>
  );
}

async function ProductDetail({ product }: { product: Product }) {
  const { t, money } = await getI18n();
  const hero = primaryImage(product.images);
  const published = isPublished(product.status);
  // Best-effort availability: skipped entirely for unpublished products (the
  // badge would contradict the not-for-sale notice), and any stock failure
  // degrades to unknown — which never blocks a purchase the reservation saga
  // might still fulfill.
  const stock = published
    ? await getStockByProductId(product.id).catch(() => null)
    : null;
  const vatRegistered = (await getShop())?.vatRegistered;
  const purchasable = published && canPurchaseStock(stock);

  return (
    <main id="main" className="stack rail">
      <nav className="crumbs field-label" aria-label={t.product.breadcrumb}>
        <a href="/catalog">{t.catalog.title}</a>
        <span aria-hidden="true"> / </span>
        <span>{product.name}</span>
      </nav>

      <div className="detail">
        <div className="detail__media">
          {hero ? (
            // eslint-disable-next-line @next/next/no-img-element
            <img
              src={hero.url}
              alt={product.name}
              className="detail__image"
              // The LCP element: never lazy-load it.
              loading="eager"
              fetchPriority="high"
            />
          ) : (
            <div className="detail__placeholder" aria-hidden="true">
              <span className="figure">{product.sku}</span>
            </div>
          )}
        </div>

        <div className="detail__body stack">
          <div className="stack" style={{ gap: '0.5rem' }}>
            {product.categoryName ? (
              <p className="field-label">{product.categoryName}</p>
            ) : null}
            <h1 className="heading-major">{product.name}</h1>
            <p className="figure detail__sku">{product.sku}</p>
          </div>

          <div>
            <p className="detail__price figure">{money(product.price, product.currency)}</p>
            {vatRegistered ? (
              <p className="field-label" style={{ margin: 0 }}>
                {t.common.vatIncluded}
              </p>
            ) : null}
          </div>

          {published ? <StockBadge stock={stock} /> : null}

          {product.description ? (
            <p className="prose">{product.description}</p>
          ) : null}

          {product.attributes.length > 0 ? (
            <table className="specs">
              <caption className="sr-only">{t.product.specifications(product.name)}</caption>
              <tbody>
                {product.attributes.map((attribute) => (
                  <tr key={attribute.key}>
                    <th scope="row" className="field-label">
                      {attribute.displayName || attribute.key}
                    </th>
                    <td className="figure">{attribute.value}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : null}

          {purchasable ? (
            <AddToCartForm
              productId={product.id}
              productName={product.name}
            />
          ) : !published ? (
            // Not-published is a normal state, not an error. Say so plainly
            // instead of rendering a buy button that would fail. (Out-of-stock
            // needs no extra branch: the StockBadge above already explains why
            // no form follows.)
            <p className="notice" role="status">
              {t.product.notForSale}
            </p>
          ) : null}
        </div>
      </div>
    </main>
  );
}
