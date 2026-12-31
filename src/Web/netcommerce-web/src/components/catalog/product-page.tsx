import { ChevronDown, CreditCard, RotateCcw, Truck } from 'lucide-react';
import type { Metadata, Route } from 'next';
import Link from 'next/link';
import { notFound } from 'next/navigation';
import type { ReactNode } from 'react';

import { Breadcrumbs } from '@/components/breadcrumbs';
import { BuyBox } from '@/components/catalog/buy-box';
import { CompareButton } from '@/components/catalog/compare-button';
import { ProductGallery } from '@/components/catalog/product-gallery';
import { ProductGrid } from '@/components/catalog/product-card';
import { RecentlyViewed, RememberViewed } from '@/components/catalog/recently-viewed';
import { WishlistButton } from '@/components/catalog/wishlist-button';
import { JsonLd } from '@/components/json-ld';
import { Section } from '@/components/section';
import { button } from '@/components/ui/button';
import { getCategories, getStockByProductId, searchCards } from '@/lib/api/catalog.server';
import { categoryPath } from '@/lib/catalog/categories';
import { isPublished, primaryImage, productHref, type Product } from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';
import type { I18n } from '@/lib/i18n';
import { stockState, type StockDto } from '@/lib/inventory/stock';
import { countryNamer } from '@/lib/orders/countries';
import { catalogCrumbs, productJsonLd } from '@/lib/seo/json-ld';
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

const SIMILAR_PRODUCTS = 4;
/** A description up to this length stands next to the photo in full, and is not repeated below. */
const SHORT_DESCRIPTION = 260;

export async function productMetadata(load: ProductLoader): Promise<Metadata> {
  const { t } = await getI18n();
  try {
    const product = await load();
    if (!product) return { title: t.notFound.short };

    // Prefer the server's own SEO fields; fall back to the name so a product
    // is never published with an empty <title>.
    const title = product.seoTitle || product.name;
    const description = product.seoDescription || product.description || undefined;
    const image = primaryImage(product.images);
    return {
      title,
      description,
      // Both addresses of a product name the same one, so search engines count them as one page.
      alternates: { canonical: productHref(product) },
      openGraph: image ? { title, description, images: [{ url: image.url, alt: product.name }] } : { title, description },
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
    <main id="main" className="container-page container-text page stack">
      <h1>{t.product.unavailableTitle}</h1>
      <div className="notice" role="alert">
        <strong>{t.product.unavailable}</strong>
        {t.product.unavailableBody}
      </div>
      <div>
        <Link className={button({ variant: 'secondary' })} href="/catalog">
          {t.product.backToCatalog}
        </Link>
      </div>
    </main>
  );
}

async function ProductDetail({ product }: { product: Product }) {
  const i18n = await getI18n();
  const { t, locale } = i18n;
  const published = isPublished(product.status);
  const [stock, shop, categories, sameCategory] = await Promise.all([
    // Best-effort: skipped for unpublished products (stock would contradict the notice), and a
    // failure means "unknown", which never blocks a purchase the shop might still fulfil.
    published ? getStockByProductId(product.id).catch(() => null) : null,
    getShop(),
    getCategories().catch(() => []),
    searchCards({ categoryId: product.categoryId, pageSize: SIMILAR_PRODUCTS + 1 }).catch(() => null),
  ]);
  const state = stockState(stock);
  const path = categoryPath(categories, product.categoryId);
  const parent = path.at(-2);
  let similar = (sameCategory?.items ?? []).filter(({ id }) => id !== product.id);
  if (similar.length < SIMILAR_PRODUCTS && parent) {
    // A small category: the row is filled up from the one above it.
    const wider = await searchCards({ categoryId: parent.id, pageSize: 2 * SIMILAR_PRODUCTS + 1 }).catch(() => null);
    const known = new Set([product.id, ...similar.map(({ id }) => id)]);
    similar = [...similar, ...(wider?.items ?? []).filter(({ id }) => !known.has(id))];
  }
  similar = similar.slice(0, SIMILAR_PRODUCTS);
  const main = primaryImage(product.images);
  const photos = [
    ...(main ? [main] : []),
    ...product.images.filter((image) => image !== main).sort((a, b) => a.displayOrder - b.displayOrder),
  ].map(({ url }) => url);
  const price = i18n.price(product.price, product.currency);
  const isShort = product.description.length <= SHORT_DESCRIPTION;
  const summary = isShort ? product.description : (product.description.split('\n')[0] ?? '');

  return (
    <main id="main" className="container-page container-pdp page pt-5! lg:pt-8!">
      <JsonLd data={productJsonLd(product, stock, shop)} />
      <RememberViewed productId={product.id} />
      <Breadcrumbs
        steps={[...catalogCrumbs(t.catalog.title, path), { name: product.name, path: productHref(product) ?? '/catalog' }]}
      />

      <div className="mt-5 grid gap-8 lg:mt-8 lg:grid-cols-[58fr_42fr] lg:grid-rows-[auto_1fr] lg:gap-x-12 lg:gap-y-14 xl:gap-x-16">
        <ProductGallery photos={photos} name={product.name} />

        <div className="min-w-0 lg:sticky lg:top-24 lg:row-span-2 lg:self-start">
          {product.categoryName ? <p className="text-secondary text-fg-3">{product.categoryName}</p> : null}
          <h1 className="mt-1 text-[clamp(1.625rem,1.4rem+1vw,2.125rem)]!">{product.name}</h1>
          <p className="mt-4 text-2xl font-semibold tabular-nums">{price}</p>
          {shop?.vatRegistered ? <p className="text-caption text-fg-3">{t.common.vatIncluded}</p> : null}
          {summary ? <p className={`mt-4 max-w-[60ch] text-fg-2 ${isShort ? 'whitespace-pre-line' : 'line-clamp-3'}`}>{summary}</p> : null}

          {published ? (
            <>
              <StockLine stock={stock} t={t} />
              {state === 'out-of-stock' ? null : (
                <BuyBox
                  productId={product.id}
                  name={product.name}
                  price={price}
                  available={stock?.availableQuantity ?? null}
                />
              )}
            </>
          ) : (
            // Not published is a normal state, not an error, so no buy button that would fail.
            <p className="notice mt-6" role="status">
              {t.product.notForSale}
            </p>
          )}

          <div className="mt-3 -ml-3 flex flex-wrap gap-x-1">
            <WishlistButton productId={product.id} name={product.name} labelled className="px-3! text-sm!" />
            <CompareButton productId={product.id} className="px-3! text-sm!" />
          </div>

          <dl className="mt-6 grid gap-5 border-t border-line-2 pt-6">
            {shop ? (
              <Assurance icon={Truck} title={t.product.delivery}>
                {t.product.deliveryBody(shop.deliveryCountries.map(countryNamer(locale)).join(', '))}
              </Assurance>
            ) : null}
            <Assurance icon={RotateCcw} title={t.product.returns}>
              {t.product.returnsBody}{' '}
              <Link className="link" href={'/legal/returns' as Route}>
                {t.nav.returns}
              </Link>
            </Assurance>
            <Assurance icon={CreditCard} title={t.product.payment}>
              {t.product.paymentBody}
            </Assurance>
          </dl>
        </div>

        <div className="min-w-0 divide-y divide-line-2 self-start border-y border-line-2">
          {isShort ? null : (
            <Fold title={t.product.description} open>
              <p className="max-w-[70ch] whitespace-pre-line text-fg-2">{product.description}</p>
            </Fold>
          )}
          <Fold title={t.product.details} open={product.attributes.length > 0}>
            <table className="table">
              <caption className="sr-only">{t.product.specifications(product.name)}</caption>
              <tbody>
                {product.attributes.map((attribute) => (
                  <tr key={attribute.key} className="last:border-0">
                    <th scope="row" className="w-2/5 font-normal! text-fg-3">
                      {attribute.displayName || attribute.key}
                    </th>
                    <td>{attribute.value}</td>
                  </tr>
                ))}
                <tr className="last:border-0">
                  <th scope="row" className="w-2/5 font-normal! text-fg-3">
                    {t.product.code}
                  </th>
                  <td className="mono">{product.sku}</td>
                </tr>
              </tbody>
            </table>
          </Fold>
          <Fold title={t.product.questions}>
            <dl className="grid gap-5">
              {t.product.faq.map(({ question, answer }) => (
                <div key={question}>
                  <dt className="font-medium">{question}</dt>
                  <dd className="mt-1 max-w-[70ch] text-fg-2">{answer}</dd>
                </div>
              ))}
            </dl>
          </Fold>
        </div>
      </div>

      {similar.length > 0 ? (
        <Section title={t.product.similar}>
          <ProductGrid products={similar} i18n={i18n} className="md:max-lg:[&>li:nth-child(4)]:hidden" />
        </Section>
      ) : null}
      <RecentlyViewed except={product.id} />
    </main>
  );
}

const STOCK_DOTS = { 'in-stock': 'bg-green', 'low-stock': 'bg-orange', 'out-of-stock': 'bg-fg-3', unknown: '' };

function StockLine({ stock, t }: { stock: StockDto | null; t: I18n['t'] }) {
  const state = stockState(stock);
  if (!stock || state === 'unknown') return null;
  const text =
    state === 'out-of-stock'
      ? t.product.outOfStock
      : state === 'low-stock'
        ? `${t.product.lowStock}, ${t.product.onlyLeft(stock.availableQuantity)}`
        : t.product.inStock;
  return (
    <div className="mt-6">
      <p className="flex items-center gap-2 text-sm font-medium">
        <span aria-hidden="true" className={`size-2 rounded-full ${STOCK_DOTS[state]}`} />
        {text}
      </p>
      {state === 'out-of-stock' ? <p className="mt-1 text-secondary text-fg-2">{t.product.outOfStockBody}</p> : null}
    </div>
  );
}

function Assurance({ icon: Icon, title, children }: { icon: typeof Truck; title: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[1.25rem_1fr] gap-x-3.5 text-secondary">
      <Icon size={20} strokeWidth={1.5} aria-hidden="true" className="row-span-2 mt-px" />
      <dt className="font-medium">{title}</dt>
      <dd className="text-fg-2">{children}</dd>
    </div>
  );
}

function Fold({ title, open, children }: { title: string; open?: boolean; children: ReactNode }) {
  return (
    <details className="accordion" open={open}>
      <summary>
        <h2 className="text-h4">{title}</h2>
        <ChevronDown size={20} strokeWidth={1.75} aria-hidden="true" />
      </summary>
      <div className="pb-6">{children}</div>
    </details>
  );
}
