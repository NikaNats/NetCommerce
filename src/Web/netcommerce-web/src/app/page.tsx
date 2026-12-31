import { ArrowRight } from 'lucide-react';
import { clsx } from 'clsx';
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
import { browsableCategories, categoryHref, topCategories, type Category } from '@/lib/catalog/categories';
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
const MAX_TILES = 6;
const CLOSE_UP_FACTS = 3;

/**
 * Home: what the shop is, its categories, what is new, one product and one category up close, its promises.
 *
 * The photos of the categories carry the page. The subcategories lend theirs to the opening and
 * to the collection, because every top category already shows its own in its tile.
 */
export default async function HomePage() {
  const i18n = await getI18n();
  const { t, locale } = i18n;
  const [categories, arrivals, shop] = await Promise.all([
    getCategories().then(browsableCategories, () => []),
    searchCards({ sort: 'newest', pageSize: NEW_ARRIVALS }).catch((cause: unknown) => {
      console.error('[home] products could not be read', cause);
      return null;
    }),
    getShop(),
  ]);
  const productsOf = async (category: Category) => ({
    category,
    products: (await searchCards({ categoryId: category.id, pageSize: COLLECTION_SIZE }).catch(() => null))?.items ?? [],
  });
  const withPhoto = categories.filter(({ imageUrl }) => imageUrl).sort((a, b) => Number(!a.parentCategoryId) - Number(!b.parentCategoryId));
  // An empty category is not worth a tile or a photo.
  const [tiles, photos] = await Promise.all([
    Promise.all(topCategories(categories).slice(0, MAX_TILES).map(productsOf)).then((all) => all.filter(hasProducts)),
    Promise.all(withPhoto.slice(0, 3).map(productsOf)).then((all) => all.filter(hasProducts)),
  ]);
  const [opening, ...rest] = photos;
  const collection = rest[0] ?? tiles.find(({ products }) => products.length === COLLECTION_SIZE);
  const [newest, ...others] = arrivals?.items ?? [];

  return (
    <main id="main" className="pb-16 md:pb-24">
      {shop ? <JsonLd data={organizationJsonLd(shop)} /> : null}
      <JsonLd data={websiteJsonLd()} />

      <Hero opening={opening?.category} i18n={i18n} />

      <div className="container-page">
        {arrivals ? null : (
          <p className="notice" role="status">
            {t.home.unavailable}
          </p>
        )}

        {tiles.length > 1 ? (
          <Section title={t.home.categories} href="/catalog" linkText={t.common.seeAll}>
            <CategoryTiles tiles={tiles} />
          </Section>
        ) : null}

        {others.length > 0 ? (
          <Section title={t.home.newArrivals} href="/catalog?sort=newest" linkText={t.common.seeAll}>
            <ProductGrid products={others} i18n={i18n} className="max-md:[&>li:nth-child(n+5)]:hidden md:max-lg:[&>li:nth-child(n+7)]:hidden 3xl:[&>li:nth-child(n+6)]:hidden" />
          </Section>
        ) : null}
      </div>

      {newest ? <CloseUp product={newest} i18n={i18n} /> : null}

      <div className="container-page">
        {collection ? <Collection {...collection} i18n={i18n} /> : null}

        <section className="mt-16 grid gap-x-12 gap-y-6 md:mt-28 lg:grid-cols-[1fr_2fr]">
          <h2 className="text-h2">{t.home.benefits}</h2>
          <ul className="border-t border-line-2">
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
        </section>
        <RecentlyViewed />
      </div>
    </main>
  );
}

interface CategoryWithProducts {
  category: Category;
  products: readonly ProductCardData[];
}

const hasProducts = ({ products }: CategoryWithProducts) => products.length > 0;

/** The title over the whole width, then the shop's things in a room. A shop without photos has a drawing. */
function Hero({ opening, i18n: { t } }: { opening?: Category; i18n: I18n }) {
  const text = (
    <>
      <p className="max-w-[46ch] text-lead text-fg-2">{t.home.lede}</p>
      <div className="mt-6 flex flex-wrap items-center gap-x-6 gap-y-3">
        <Link className={button({ size: 'lg' })} href="/catalog">
          {t.common.browseCatalog}
          <ArrowRight size={20} strokeWidth={1.75} aria-hidden="true" />
        </Link>
        <Link className="link touch text-base font-medium" href={'/catalog?sort=newest' as Route}>
          {t.home.newProducts}
        </Link>
      </div>
    </>
  );

  if (!opening?.imageUrl) {
    return (
      <section className="container-page grid items-center gap-x-12 gap-y-8 py-10 md:py-14 lg:min-h-[30rem] lg:grid-cols-[1.3fr_1fr]">
        <div className="@container min-w-0">
          {/* The Georgian title takes three lines on a phone; the space is kept until its font arrives. */}
          <h1 className="text-hero @max-[34rem]:lang-ka:min-h-[3lh]">{t.home.title}</h1>
          <div className="mt-5">{text}</div>
        </div>
        <div className="mx-auto w-full max-w-[34rem]">
          <StillLifeDrawing />
        </div>
      </section>
    );
  }

  return (
    <section className="container-page pt-8 md:pt-12">
      <div className="grid gap-x-12 gap-y-5 lg:grid-cols-[minmax(0,1.75fr)_minmax(0,1fr)] lg:items-end">
        <div className="@container min-w-0">
          <h1 className="text-hero @max-[34rem]:lang-ka:min-h-[3lh]">{t.home.title}</h1>
        </div>
        <div>{text}</div>
      </div>
      <Link
        href={categoryHref(opening) as Route}
        className="group relative mt-8 block aspect-[4/3] overflow-hidden bg-muted max-md:-mx-(--page-padding) md:mt-10 md:aspect-[2/1] md:rounded-2xl lg:aspect-[8/3]"
      >
        <ProductImage src={opening.imageUrl} alt="" sizes="(min-width: 1440px) 1344px, (min-width: 1024px) 94vw, (min-width: 768px) 125vw, 200vw" eager />
        <PhotoLabel>{opening.name}</PhotoLabel>
      </Link>
    </section>
  );
}

/** The name of what a photo leads to, on a ground of its own, because a photo can have any colour. */
function PhotoLabel({ children }: { children: string }) {
  return (
    <span className="absolute bottom-3 left-3 inline-flex min-h-10 items-center gap-2 rounded-md bg-bg px-3.5 text-sm font-medium transition-colors group-hover:bg-primary group-hover:text-on-primary md:bottom-4 md:left-4">
      {children}
      <ArrowRight size={16} strokeWidth={1.75} aria-hidden="true" />
    </span>
  );
}

/** Five categories fill a mosaic with a large first one. Any other number makes an even row. */
function CategoryTiles({ tiles }: { tiles: readonly CategoryWithProducts[] }) {
  const mosaic = tiles.length === 5;
  return (
    <ul
      className={clsx(
        'grid grid-cols-2 gap-x-4 gap-y-6 md:gap-x-6 md:gap-y-8',
        mosaic ? 'lg:grid-cols-4' : 'md:grid-cols-[repeat(auto-fit,minmax(9rem,1fr))]',
      )}
    >
      {tiles.map(({ category, products }, at) => {
        const large = mosaic && at === 0;
        return (
          <li key={category.id} className={clsx(large && 'col-span-2 lg:row-span-2')}>
            <Link href={categoryHref(category) as Route} className="group flex h-full flex-col gap-3 rounded-lg">
              <span
                className={clsx(
                  'relative block overflow-hidden rounded-lg bg-muted',
                  large ? 'aspect-[4/3] lg:aspect-auto lg:flex-1' : 'aspect-square',
                )}
              >
                <ProductImage
                  src={category.imageUrl ?? products[0]!.imageUrl}
                  alt=""
                  sizes={large ? '(min-width: 1440px) 660px, (min-width: 1024px) 48vw, 94vw' : '(min-width: 1440px) 320px, (min-width: 1024px) 24vw, 48vw'}
                  className="transition-transform duration-250 ease-standard group-hover:scale-[1.02]"
                />
              </span>
              <span className="text-product underline-offset-4 group-hover:underline">{category.name}</span>
            </Link>
          </li>
        );
      })}
    </ul>
  );
}

/** One product as large as the window allows: its photo on one half, a few facts and the way to it on the other. */
async function CloseUp({ product, i18n: { t, price } }: { product: ProductCardData; i18n: I18n }) {
  const details = await getProductById(product.id).catch(() => null);
  if (!details) return null;
  return (
    <section aria-labelledby="close-up" className="mt-16 grid bg-muted md:mt-28 md:grid-cols-2">
      <Link
        href={product.href as Route}
        tabIndex={-1}
        aria-hidden="true"
        className="relative block aspect-square max-h-[45rem] w-full overflow-hidden"
      >
        <ProductImage src={product.imageUrl} alt="" sizes="(min-width: 768px) 50vw, 100vw" className="outline-none" />
      </Link>
      <div className="self-center px-(--page-padding) pt-8 pb-12 md:py-12 lg:pl-16">
        <div className="max-w-lg">
          <h2 id="close-up" className="text-page">
            {product.name}
          </h2>
          <p className="mt-4 line-clamp-4 text-lead text-fg-2">{details.description}</p>
          {details.attributes.length > 0 ? (
            <dl className="mt-6 border-t border-line-3 text-secondary">
              {details.attributes.slice(0, CLOSE_UP_FACTS).map(({ key, displayName, value }) => (
                <div key={key} className="flex justify-between gap-6 border-b border-line-3 py-3">
                  <dt className="text-fg-2">{displayName || key}</dt>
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
      </div>
    </section>
  );
}

/** One category: its photo with the products next to it, or only the products when it has none. */
function Collection({ category, products, i18n }: CategoryWithProducts & { i18n: I18n }) {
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

  if (!category.imageUrl) {
    return (
      <section className="mt-16 grid gap-8 md:mt-28 lg:grid-cols-[1fr_2.2fr] lg:gap-16">
        <div className="lg:self-center">
          {text}
          {more}
        </div>
        <div className="min-w-0">
          <ProductGrid products={products} i18n={i18n} />
        </div>
      </section>
    );
  }
  return (
    <section className="mt-16 grid items-center gap-x-12 gap-y-8 md:mt-28 lg:grid-cols-[minmax(0,1fr)_minmax(0,2.2fr)]">
      <div className="min-w-0 max-lg:order-2">
        {text}
        <ul className="mt-5 grid gap-1 sm:max-lg:grid-cols-2">
          {products.map((product) => (
            <li key={product.id}>
              <ProductRow product={product} i18n={i18n} />
            </li>
          ))}
        </ul>
        {more}
      </div>
      <div className="relative aspect-[4/3] overflow-hidden bg-muted max-md:-mx-(--page-padding) md:aspect-[5/3] md:rounded-2xl">
        <ProductImage src={category.imageUrl} alt="" sizes="(min-width: 1440px) 900px, (min-width: 1024px) 66vw, 125vw" />
      </div>
    </section>
  );
}

function Benefit({ drawing, title, children }: { drawing: ReactNode; title: string; children: string }) {
  return (
    <li className="grid grid-cols-[6rem_1fr] items-center gap-x-5 border-b border-line-2 py-5 md:grid-cols-[8rem_1fr_1.4fr] md:gap-x-8">
      <div className="max-md:row-span-2">{drawing}</div>
      <h3 className="text-h4 max-md:self-end">{title}</h3>
      <p className="max-w-[46ch] text-secondary text-fg-2 max-md:mt-1 max-md:self-start">{children}</p>
    </li>
  );
}
