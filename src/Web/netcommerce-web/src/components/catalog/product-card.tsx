import Link from 'next/link';
import type { Route } from 'next';
import { clsx } from 'clsx';

import { ProductImage } from '@/components/catalog/product-image';
import { QuickAdd } from '@/components/catalog/quick-add';
import { WishlistButton } from '@/components/catalog/wishlist-button';
import { Badge } from '@/components/ui/badge';
import type { ProductCardData } from '@/lib/catalog/card';
import type { I18n } from '@/lib/i18n';

const GRID_SIZES = '(min-width: 1920px) 270px, (min-width: 1280px) 330px, (min-width: 768px) 32vw, 48vw';

/**
 * A product in a list: photo, name, price. No frame and no shadow, so that the photos carry
 * the page. The link of the name covers the card, and the buttons lie above it.
 *
 * It has no hooks, so server pages and lists built in the browser share it. Both pass their i18n.
 */
export function ProductCard({
  product,
  i18n: { t, price },
  layout = 'grid',
  eager = false,
  heading: Heading = 'h3',
}: {
  product: ProductCardData;
  i18n: I18n;
  layout?: 'grid' | 'list';
  eager?: boolean;
  heading?: 'h2' | 'h3';
}) {
  const soldOut = product.stock === 'out-of-stock';
  const list = layout === 'list';

  return (
    <article
      className={clsx(
        'group @container relative',
        list ? 'grid grid-cols-[6.5rem_1fr] gap-4 md:grid-cols-[10rem_1fr] md:gap-6' : 'flex h-full flex-col gap-3',
      )}
    >
      <div className="relative aspect-square overflow-hidden rounded-lg bg-muted">
        <ProductImage
          src={product.imageUrl}
          alt=""
          sizes={list ? '160px' : GRID_SIZES}
          eager={eager}
          className={clsx(
            'transition-[transform,opacity] duration-250 ease-standard group-hover:scale-[1.02]',
            soldOut && 'opacity-55',
          )}
        />
        {product.secondImageUrl && !soldOut && !list ? (
          // Only for a pointer that can hover, so a phone never downloads it.
          <span className="absolute inset-0 hidden opacity-0 transition-opacity duration-250 group-hover:opacity-100 [@media(hover:hover)]:block">
            <ProductImage src={product.secondImageUrl} alt="" sizes={GRID_SIZES} />
          </span>
        ) : null}
        {soldOut ? (
          <span className="absolute top-2 left-2">
            <Badge tone={list ? 'gray' : 'plain'}>{t.product.outOfStock}</Badge>
          </span>
        ) : null}
        {list ? null : (
          // With a ground of its own: a photo is light in the dark theme too.
          <span className="absolute top-2 right-2 z-1">
            <WishlistButton
              productId={product.id}
              name={product.name}
              className="touch size-9! bg-bg hover:bg-muted active:bg-active"
            />
          </span>
        )}
        {list || soldOut ? null : <QuickAdd productId={product.id} name={product.name} onPhoto />}
      </div>

      <div className={clsx('flex min-w-0 flex-col', list && 'justify-center md:flex-row md:items-center md:gap-8')}>
        <div className={clsx('min-w-0', list && 'md:flex-1')}>
          <Heading className="line-clamp-2 text-product">
            <Link href={product.href as Route} className="after:absolute after:inset-0 after:rounded-lg">
              {product.name}
            </Link>
          </Heading>
          {product.categoryName ? <p className="mt-0.5 truncate text-caption text-fg-3">{product.categoryName}</p> : null}
        </div>
        <div className={clsx('mt-1.5', list && 'flex min-h-11 items-center justify-between gap-2 md:mt-0 md:gap-6')}>
          <p className="text-price">{price(product.price, product.currency)}</p>
          {product.stock === 'low-stock' && !list ? (
            <p className="mt-0.5 text-caption text-orange">{t.product.lowStock}</p>
          ) : null}
          {list ? (
            <span className="relative z-1 flex items-center">
              <WishlistButton productId={product.id} name={product.name} />
              {soldOut ? null : <QuickAdd productId={product.id} name={product.name} />}
            </span>
          ) : null}
        </div>
      </div>
    </article>
  );
}

export function ProductGrid({
  products,
  i18n,
  layout = 'grid',
  /** A sidebar next to the grid takes the room of one column. */
  narrow = false,
  eagerCount = 0,
  heading,
  className,
}: {
  products: readonly ProductCardData[];
  i18n: I18n;
  layout?: 'grid' | 'list';
  narrow?: boolean;
  eagerCount?: number;
  heading?: 'h2' | 'h3';
  className?: string;
}) {
  return (
    <ul
      className={
        layout === 'list'
          ? 'grid gap-6 [&>li+li]:border-t [&>li+li]:border-line [&>li+li]:pt-6'
          : clsx(
              'grid grid-cols-2 gap-x-4 gap-y-8 md:grid-cols-3 md:gap-x-6 md:gap-y-10',
              narrow ? 'xl:grid-cols-4' : 'lg:grid-cols-4 3xl:grid-cols-5',
              className,
            )
      }
    >
      {products.map((product, at) => (
        <li key={product.id} className="min-w-0">
          <ProductCard product={product} i18n={i18n} layout={layout} eager={at < eagerCount} heading={heading} />
        </li>
      ))}
    </ul>
  );
}
