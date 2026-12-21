import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import { getStockByProductId } from '@/lib/api/catalog.server';
import { isPublished, primaryImage, type Product } from '@/lib/catalog/products';
import { canPurchaseStock } from '@/lib/inventory/stock';
import { formatMoney } from '@/lib/format/money';
import { AddToCartForm } from '@/components/catalog/add-to-cart-form';
import { StockBadge } from '@/components/catalog/stock-badge';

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
  try {
    const product = await load();
    if (!product) return { title: 'Not found' };

    return {
      // Prefer the server's own SEO fields; fall back to the name so a product
      // is never published with an empty <title>.
      title: product.seoTitle || product.name,
      description: product.seoDescription || product.description || undefined,
    };
  } catch {
    // Must match the outage notice in the body, so not "Not found".
    return { title: 'Temporarily unavailable', robots: { index: false } };
  }
}

export async function renderProductPage(load: ProductLoader) {
  let product: Product | null;

  try {
    product = await load();
  } catch (cause) {
    return (
      <CatalogUnavailable
        fault={
          cause instanceof Error
            ? cause.message
            : 'The catalog service could not be reached.'
        }
      />
    );
  }

  if (!product) notFound();

  return <ProductDetail product={product} />;
}

function CatalogUnavailable({ fault }: { fault: string }) {
  return (
    <main id="main" className="stack rail">
      <nav className="crumbs field-label" aria-label="Breadcrumb">
        <a href="/catalog">Catalog</a>
      </nav>
      <section className="notice" role="alert">
        <strong>Catalog temporarily unavailable</strong>
        <p style={{ margin: 0 }}>
          We could not reach the catalog service, so this product cannot be shown
          right now. This is a fault on our side — the item has not been
          withdrawn.
        </p>
        <p className="figure" style={{ margin: '0.5rem 0 0' }}>
          {fault}
        </p>
        <div style={{ marginTop: '1rem' }}>
          <a className="btn" href="/catalog">
            Back to catalog
          </a>
        </div>
      </section>
    </main>
  );
}

async function ProductDetail({ product }: { product: Product }) {
  const hero = primaryImage(product.images);
  const published = isPublished(product.status);
  // Best-effort availability: skipped entirely for unpublished products (the
  // badge would contradict the not-for-sale notice), and any stock failure
  // degrades to unknown — which never blocks a purchase the reservation saga
  // might still fulfill.
  const stock = published
    ? await getStockByProductId(product.id).catch(() => null)
    : null;
  const purchasable = published && canPurchaseStock(stock);

  return (
    <main id="main" className="stack rail">
      <nav className="crumbs field-label" aria-label="Breadcrumb">
        <a href="/catalog">Catalog</a>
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

          <p className="detail__price figure">
            {formatMoney(product.price, product.currency)}
          </p>

          {published ? <StockBadge stock={stock} /> : null}

          {product.description ? (
            <p className="prose">{product.description}</p>
          ) : null}

          {product.attributes.length > 0 ? (
            <table className="specs">
              <caption className="sr-only">Specifications for {product.name}</caption>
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
              This item is <strong>{product.status.toLowerCase()}</strong> and is
              not available to buy yet.
            </p>
          ) : null}
        </div>
      </div>
    </main>
  );
}
