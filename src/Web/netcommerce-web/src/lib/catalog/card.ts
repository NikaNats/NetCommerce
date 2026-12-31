import {
  primaryImage,
  productHref,
  type Product,
  type ProductAttribute,
  type ProductListItem,
} from '@/lib/catalog/products';
import { stockState, type Availability, type StockState } from '@/lib/inventory/stock';

/** What a product card shows. Plain data, so that it can also be sent to the browser. */
export interface ProductCardData {
  id: string;
  href: string;
  name: string;
  sku: string;
  price: number;
  currency: string;
  imageUrl: string | null;
  secondImageUrl: string | null;
  categoryName: string | null;
  stock: StockState;
  /** Only on cards made from a whole product: the comparison shows them. */
  attributes?: ProductAttribute[];
}

export function cardFromListItem(product: ProductListItem, stock: Availability | null): ProductCardData {
  return {
    id: product.id,
    href: productHref(product) ?? '/catalog',
    name: product.name,
    sku: product.sku,
    price: product.price,
    currency: product.currency,
    imageUrl: product.primaryImageUrl ?? null,
    secondImageUrl: product.secondaryImageUrl ?? null,
    categoryName: product.categoryName || null,
    stock: stockState(stock),
  };
}

export function cardFromProduct(product: Product, stock: Availability | null): ProductCardData {
  const image = primaryImage(product.images);
  return {
    id: product.id,
    href: productHref(product) ?? '/catalog',
    name: product.name,
    sku: product.sku,
    price: product.price,
    currency: product.currency,
    imageUrl: image?.url ?? null,
    secondImageUrl: product.images.find((other) => other !== image)?.url ?? null,
    categoryName: product.categoryName || null,
    stock: stockState(stock),
    attributes: product.attributes,
  };
}
