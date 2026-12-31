import Link from 'next/link';
import type { Route } from 'next';

import { ProductImage } from '@/components/catalog/product-image';
import type { ProductCardData } from '@/lib/catalog/card';
import type { I18n } from '@/lib/i18n';

/** A product on one line: a small photo, the name and the price. For lists beside the main thing. */
export function ProductRow({ product, i18n: { price } }: { product: ProductCardData; i18n: I18n }) {
  return (
    <Link
      href={product.href as Route}
      className="-mx-2 flex items-center gap-4 rounded-lg p-2 transition-colors hover:bg-hover"
    >
      <span className="relative size-18 shrink-0 overflow-hidden rounded-md bg-muted">
        <ProductImage src={product.imageUrl} alt="" sizes="72px" />
      </span>
      <span className="min-w-0">
        <span className="line-clamp-2 text-sm font-medium">{product.name}</span>
        <span className="mt-0.5 block text-sm text-fg-2 tabular-nums">{price(product.price, product.currency)}</span>
      </span>
    </Link>
  );
}
