import { ArrowRight } from 'lucide-react';
import type { Metadata, Route } from 'next';
import Link from 'next/link';
import type { ReactNode } from 'react';

import { ProductGrid } from '@/components/catalog/product-card';
import { ProductImage } from '@/components/catalog/product-image';
import { ProductRow } from '@/components/catalog/product-row';
import { RecentlyViewed } from '@/components/catalog/recently-viewed';
import { CourierDrawing, OpenBoxDrawing, ParcelDrawing, StillLifeDrawing } from '@/components/illustrations';
import { JsonLd } from '@/components/json-ld';
import { Section } from '@/components/section';
import { button } from '@/components/ui/button';
import { getCategories, getProductById, searchCards } from '@/lib/api/catalog.server';
import { categoryHref, topCategories, type Category } from '@/lib/catalog/categories';
import type { ProductCardData } from '@/lib/catalog/card';
import type { I18n } from '@/lib/i18n';
import { getI18n } from '@/lib/i18n/server';
import { countryNamer } from '@/lib/orders/countries';
import { organizationJsonLd, websiteJsonLd } from '@/lib/seo/json-ld';
import { getShop } from '@/lib/shop/shop.server';

// Rendered per request: the API is not reachable while the image is built.
export const dynamic = 'force-dynamic';

export const metadata: Metadata = { alternates: { canonical: '/' } };

/** The newest one is shown large, the others in a grid. */
const NEW_ARRIVALS = 1 + 8;
const COLLECTION_SIZE = 4;
const CLOSE_UP_FACTS = 3;

/** Home: what the shop is, its categories, what is new, one product and one category up close, its promises. */
export default async function HomePage() {
  const i18n = await getI18n();
  const { t, locale } = i18n;
  const [categories, arrivals, shop] = await Promise.all([
    getCategories().then(topCategories, () => []),
    searchCards({ sort: 'newest', pageSize: NEW_ARRIVALS }).catch((cause: unknown) => {
      console.error('[home] products could not be read', cause);
      return null;
    }),
    getShop(),
  ]);
  // One product per category stands for it; an empty category is not worth a tile.
  const tiles = (
    await Promise.all(
      categories.slice(0, 6).map(async (category) => {
        const products = await searchCards({ categoryId: category.id, pageSize: COLLECTION_SIZE }).catch(() => null);
        return { category, products: products?.items ?? [] };
      }),
    )
  ).filter(({ products }) => products.length > 0);
  const full = tiles.filter(({ products }) => products.length === COLLECTION_SIZE);
  // One with a photo of its own can carry the wide part of the page.
  const collection = full.find(({ category }) => category.imageUrl) ?? full[0];
  const [newest, ...others] = arrivals?.items ?? [];

  return (
    <main id="main" className="pb-16 md:pb-24">
      {shop ? <JsonLd data={organizationJsonLd(shop)} /> : null}
      <JsonLd data={websiteJsonLd()} />

      <div className="container-page">
        <section className="grid items-center gap-x-12 gap-y-8 py-10 md:py-14 lg:min-h-[30rem] lg:grid-cols-[1.3fr_1fr]">
          <div className="@container min-w-0">
            {/* The Georgian title takes three lines on a phone; the space is kept until its font arrives. */}
            <h1 className="text-hero @max-[34rem]:lang-ka:min-h-[3lh]">{t.home.title}</h1>
            <p className="mt-5 max-w-[46ch] text-lead text-fg-2">{t.home.lede}</p>
            <div className="mt-8 flex flex-wrap items-center gap-x-6 gap-y-3">
              <Link className={button({ size: 'lg' })} href="/catalog">
                {t.common.browseCatalog}
                <ArrowRight size={20} strokeWidth={1.75} aria-hidden="true" />
              </Link>
              <Link className="link touch text-base font-medium" href={'/catalog?sort=newest' as Route}>
                {t.home.newProducts}
              </Link>
            </div>
          </div>
          <div className="mx-auto w-full max-w-[34rem]">
            <StillLifeDrawing />
          </div>
        </section>

        {arrivals ? null : (
          <p className="notice" role="status">
            {t.home.unavailable}
          </p>
        )}

        {tiles.length > 1 ? (
          <Section title={t.home.categories} href="/catalog" linkText={t.common.seeAll}>
            <ul className="-mx-(--page-padding) flex snap-x scroll-px-(--page-padding) gap-4 overflow-x-auto px-(--page-padding) scrollbar-none md:mx-0 md:grid md:grid-cols-[repeat(auto-fit,minmax(7.5rem,1fr))] md:gap-6 md:overflow-visible md:px-0">
              {tiles.map(({ category, products }) => (
                <li key={category.id} className="w-[42vw] max-w-56 shrink-0 snap-start md:w-auto md:max-w-none">
                  <CategoryTile category={category} imageUrl={products[0]!.imageUrl} />
                </li>
              ))}
            </ul>
          </Section>
        ) : null}

        {others.length > 0 ? (
          <Section title={t.home.newArrivals} href="/catalog?sort=newest" linkText={t.common.seeAll}>
            <ProductGrid products={others} i18n={i18n} className="max-md:[&>li:nth-child(n+5)]:hidden md:max-lg:[&>li:nth-child(n+7)]:hidden" />
          </Section>
        ) : null}

        {newest ? <CloseUp product={newest} i18n={i18n} /> : null}
      </div>

      {collection ? <Collection {...collection} i18n={i18n} /> : null}

      <div className="container-page">
        <Section title={t.home.benefits}>
          <ul className="grid gap-10 md:grid-cols-3 md:gap-12">
            {shop ? (
              <Benefit drawing={<CourierDrawing />} title={t.home.delivery}>
                {t.home.deliveryBody(shop.deliveryCountries.map(countryNamer(locale)).join(', '))}
              </Benefit>
            ) : null}
            <Benefit drawing={<OpenBoxDrawing />} title={t.home.returns}>
              {t.home.returnsBody}
            </Benefit>
            <Benefit drawing={<ParcelDrawing />} title={t.home.cancel}>
              {t.home.cancelBody}
            </Benefit>
          </ul>
        </Section>
        <RecentlyViewed />
      </div>
    </main>
  );
}

function CategoryTile({ category, imageUrl }: { category: Category; imageUrl: string | null }) {
  return (
    <Link href={categoryHref(category) as Route} className="group block rounded-lg">
      <span className="relative block aspect-square overflow-hidden rounded-lg bg-muted">
        <ProductImage
          src={imageUrl}
          alt=""
          sizes="(min-width: 768px) 20vw, 42vw"
          className="transition-transform duration-250 group-hover:scale-[1.02]"
        />
      </span>
      <span className="mt-3 block text-product underline-offset-4 group-hover:underline">{category.name}</span>
    </Link>
  );
}

/** One product with room around it: a large photo, a few facts, and the way to its page. */
async function CloseUp({ product, i18n: { t, price } }: { product: ProductCardData; i18n: I18n }) {
  const details = await getProductById(product.id).catch(() => null);
  if (!details) return null;
  return (
    <section
      aria-labelledby="close-up"
      className="mt-16 grid items-center gap-x-12 gap-y-6 md:mt-24 md:grid-cols-2 lg:gap-x-20"
    >
      <Link
        href={product.href as Route}
        tabIndex={-1}
        aria-hidden="true"
        className="group relative block aspect-square overflow-hidden rounded-2xl bg-muted"
      >
        <ProductImage
          src={product.imageUrl}
          alt=""
          sizes="(min-width: 1440px) 640px, (min-width: 768px) 46vw, 92vw"
          className="transition-transform duration-250 group-hover:scale-[1.02]"
        />
      </Link>
      <div className="max-w-lg">
        <p className="text-secondary text-fg-3">{t.home.closeUp}</p>
        <h2 id="close-up" className="mt-1 text-h2">
          {product.name}
        </h2>
        <p className="mt-4 line-clamp-4 text-lead text-fg-2">{details.description}</p>
        {details.attributes.length > 0 ? (
          <dl className="mt-6 border-t border-line-2 text-secondary">
            {details.attributes.slice(0, CLOSE_UP_FACTS).map(({ key, displayName, value }) => (
              <div key={key} className="flex justify-between gap-6 border-b border-line-2 py-3">
                <dt className="text-fg-3">{displayName || key}</dt>
                <dd className="text-right">{value}</dd>
              </div>
            ))}
          </dl>
        ) : null}
        <div className="mt-8 flex flex-wrap items-center gap-x-6 gap-y-3">
          <Link className={button({ size: 'lg' })} href={product.href as Route}>
            {t.home.details}
            <span className="sr-only">: {product.name}</span>
          </Link>
          <p className="text-xl font-semibold tabular-nums">{price(product.price, product.currency)}</p>
        </div>
      </div>
    </section>
  );
}

/** One category: its photo with the products next to it, or only the products when it has none. */
function Collection({
  category,
  products,
  i18n,
}: {
  category: Category;
  products: readonly ProductCardData[];
  i18n: I18n;
}) {
  const { t } = i18n;
  const text = (
    <>
      <h2 className="text-h2">{category.name}</h2>
      {category.description ? <p className="mt-3 max-w-md text-fg-2">{category.description}</p> : null}
    </>
  );
  const more = (
    <Link className={button({ variant: 'secondary', className: 'mt-6' })} href={categoryHref(category) as Route}>
      {t.common.seeAll}
      <span className="sr-only">: {category.name}</span>
    </Link>
  );

  return (
    <div className="mt-16 bg-subtle md:mt-24">
      {category.imageUrl ? (
        <div className="container-page grid items-center gap-x-12 gap-y-8 py-12 md:py-20 lg:grid-cols-[1.9fr_1fr]">
          <div className="relative aspect-[4/3] overflow-hidden rounded-2xl bg-muted sm:aspect-[5/3]">
            <ProductImage src={category.imageUrl} alt="" sizes="(min-width: 1440px) 860px, (min-width: 1024px) 62vw, 92vw" />
          </div>
          <div className="min-w-0">
            {text}
            <ul className="mt-5 grid gap-1 sm:grid-cols-2 lg:grid-cols-1">
              {products.map((product) => (
                <li key={product.id}>
                  <ProductRow product={product} i18n={i18n} />
                </li>
              ))}
            </ul>
            {more}
          </div>
        </div>
      ) : (
        <div className="container-page grid gap-8 py-12 md:py-16 lg:grid-cols-[1fr_2.2fr] lg:gap-16">
          <div className="lg:self-center">
            {text}
            {more}
          </div>
          <div className="min-w-0">
            <ProductGrid products={products} i18n={i18n} />
          </div>
        </div>
      )}
    </div>
  );
}

function Benefit({ drawing, title, children }: { drawing: ReactNode; title: string; children: string }) {
  return (
    <li className="max-md:grid max-md:grid-cols-[6.5rem_1fr] max-md:gap-x-5">
      <div className="w-26 max-md:row-span-2 md:w-40">{drawing}</div>
      <h3 className="text-h4 md:mt-4">{title}</h3>
      <p className="mt-1.5 max-w-[42ch] text-secondary text-fg-2">{children}</p>
    </li>
  );
}
