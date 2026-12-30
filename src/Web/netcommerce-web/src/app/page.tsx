import { ArrowRight, RotateCcw, ShieldCheck, Truck } from 'lucide-react';
import type { Metadata, Route } from 'next';
import Link from 'next/link';

import { ProductGrid } from '@/components/catalog/product-card';
import { ProductImage } from '@/components/catalog/product-image';
import { RecentlyViewed } from '@/components/catalog/recently-viewed';
import { StillLifeDrawing } from '@/components/illustrations';
import { JsonLd } from '@/components/json-ld';
import { Section } from '@/components/section';
import { button } from '@/components/ui/button';
import { getCategories, searchCards } from '@/lib/api/catalog.server';
import { categoryHref, topCategories, type Category } from '@/lib/catalog/categories';
import { getI18n } from '@/lib/i18n/server';
import { countryNamer } from '@/lib/orders/countries';
import { organizationJsonLd, websiteJsonLd } from '@/lib/seo/json-ld';
import { getShop } from '@/lib/shop/shop.server';

// Rendered per request: the API is not reachable while the image is built.
export const dynamic = 'force-dynamic';

export const metadata: Metadata = { alternates: { canonical: '/' } };

const NEW_ARRIVALS = 8;
const COLLECTION_SIZE = 4;

/** Home: what the shop is, its categories, what is new, one category up close, and its promises. */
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
  const collection = tiles.find(({ products }) => products.length === COLLECTION_SIZE);

  return (
    <main id="main" className="pb-16 md:pb-24">
      {shop ? <JsonLd data={organizationJsonLd(shop)} /> : null}
      <JsonLd data={websiteJsonLd()} />

      <div className="container-page">
        <section className="grid items-center gap-x-12 gap-y-8 py-10 md:py-14 lg:min-h-[30rem] lg:grid-cols-[1.05fr_1fr]">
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
          <div className="mx-auto w-full max-w-[35rem]">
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
            <ul className="-mx-(--page-padding) flex snap-x scroll-px-(--page-padding) gap-4 overflow-x-auto px-(--page-padding) scrollbar-none md:mx-0 md:grid md:grid-cols-[repeat(auto-fit,minmax(10rem,1fr))] md:gap-6 md:overflow-visible md:px-0">
              {tiles.map(({ category, products }) => (
                <li key={category.id} className="w-[42vw] max-w-56 shrink-0 snap-start md:w-auto md:max-w-none">
                  <CategoryTile category={category} imageUrl={products[0]!.imageUrl} />
                </li>
              ))}
            </ul>
          </Section>
        ) : null}

        {arrivals && arrivals.items.length > 0 ? (
          <Section title={t.home.newArrivals} href="/catalog?sort=newest" linkText={t.common.seeAll}>
            <ProductGrid products={arrivals.items} i18n={i18n} />
          </Section>
        ) : null}
      </div>

      {collection ? (
        <div className="mt-16 bg-subtle md:mt-24">
          <div className="container-page grid gap-8 py-12 md:py-16 lg:grid-cols-[1fr_2.2fr] lg:gap-16">
            <div className="max-w-md lg:self-center">
              <h2 className="text-h2">{collection.category.name}</h2>
              {collection.category.description ? (
                <p className="mt-3 text-fg-2">{collection.category.description}</p>
              ) : null}
              <Link
                className={button({ variant: 'secondary', className: 'mt-6' })}
                href={categoryHref(collection.category) as Route}
              >
                {t.common.seeAll}
                <span className="sr-only">: {collection.category.name}</span>
              </Link>
            </div>
            <div className="min-w-0">
              <ProductGrid products={collection.products} i18n={i18n} />
            </div>
          </div>
        </div>
      ) : null}

      <div className="container-page">
        <Section title={t.home.benefits}>
          <ul className="grid gap-8 md:grid-cols-3 md:gap-12">
            {shop ? (
              <Benefit icon={Truck} title={t.home.delivery}>
                {t.home.deliveryBody(shop.deliveryCountries.map(countryNamer(locale)).join(', '))}
              </Benefit>
            ) : null}
            <Benefit icon={RotateCcw} title={t.home.returns}>
              {t.home.returnsBody}
            </Benefit>
            <Benefit icon={ShieldCheck} title={t.home.cancel}>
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

function Benefit({ icon: Icon, title, children }: { icon: typeof Truck; title: string; children: string }) {
  return (
    <li>
      <Icon size={24} strokeWidth={1.5} aria-hidden="true" />
      <h3 className="mt-4 text-h4">{title}</h3>
      <p className="mt-1.5 max-w-[42ch] text-secondary text-fg-2">{children}</p>
    </li>
  );
}
