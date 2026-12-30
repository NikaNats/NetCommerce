import type { Category } from '@/lib/catalog/categories';
import { categoryHref } from '@/lib/catalog/categories';
import { productHref, type Product } from '@/lib/catalog/products';
import { siteOrigin } from '@/lib/config';
import { stockState, type StockDto } from '@/lib/inventory/stock';
import type { Shop } from '@/lib/shop/details';

/**
 * schema.org descriptions of the pages. Only facts that the shop holds are stated: there are no
 * ratings, because the shop does not collect them, and no delivery price, because it depends on
 * the basket. Delivery and return terms are those of the legal pages.
 */
const absolute = (path: string) => `${siteOrigin()}${path}`;

const RETURN_DAYS = 14;
const LONGEST_DELIVERY_DAYS = 30;

const returnPolicy = (countries: string[]) => ({
  '@type': 'MerchantReturnPolicy',
  applicableCountry: countries,
  returnPolicyCategory: 'https://schema.org/MerchantReturnFiniteReturnWindow',
  merchantReturnDays: RETURN_DAYS,
  returnMethod: 'https://schema.org/ReturnByMail',
  returnFees: 'https://schema.org/ReturnFeesCustomerResponsibility',
  merchantReturnLink: absolute('/legal/returns'),
});

export function organizationJsonLd(shop: Shop) {
  const { legalName, address, email, phone } = shop.seller;
  return {
    '@context': 'https://schema.org',
    '@type': 'OnlineStore',
    name: 'NetCommerce',
    url: absolute('/'),
    logo: absolute('/icon.svg'),
    legalName: legalName || undefined,
    address: address || undefined,
    email: email || undefined,
    telephone: phone || undefined,
    hasMerchantReturnPolicy: returnPolicy(shop.deliveryCountries),
  };
}

export function websiteJsonLd() {
  return {
    '@context': 'https://schema.org',
    '@type': 'WebSite',
    name: 'NetCommerce',
    url: absolute('/'),
    potentialAction: {
      '@type': 'SearchAction',
      target: { '@type': 'EntryPoint', urlTemplate: `${absolute('/catalog')}?q={search_term_string}` },
      'query-input': 'required name=search_term_string',
    },
  };
}

export function breadcrumbJsonLd(steps: { name: string; path: string }[]) {
  return {
    '@context': 'https://schema.org',
    '@type': 'BreadcrumbList',
    itemListElement: steps.map(({ name, path }, at) => ({
      '@type': 'ListItem',
      position: at + 1,
      name,
      item: absolute(path),
    })),
  };
}

const AVAILABILITY = {
  'in-stock': 'https://schema.org/InStock',
  'low-stock': 'https://schema.org/LimitedAvailability',
  'out-of-stock': 'https://schema.org/OutOfStock',
  unknown: undefined,
};

export function productJsonLd(product: Product, stock: StockDto | null, shop: Shop | null) {
  const url = absolute(productHref(product) ?? '/catalog');
  return {
    '@context': 'https://schema.org',
    '@type': 'Product',
    name: product.name,
    description: product.description || undefined,
    sku: product.sku,
    image: product.images.map((image) => image.url),
    category: product.categoryName || undefined,
    additionalProperty: product.attributes.map((attribute) => ({
      '@type': 'PropertyValue',
      name: attribute.displayName || attribute.key,
      value: attribute.value,
    })),
    offers: {
      '@type': 'Offer',
      url,
      price: product.price,
      priceCurrency: product.currency,
      itemCondition: 'https://schema.org/NewCondition',
      availability: AVAILABILITY[stockState(stock)],
      hasMerchantReturnPolicy: shop ? returnPolicy(shop.deliveryCountries) : undefined,
      shippingDetails: shop?.deliveryCountries.map((country) => ({
        '@type': 'OfferShippingDetails',
        shippingDestination: { '@type': 'DefinedRegion', addressCountry: country },
        deliveryTime: {
          '@type': 'ShippingDeliveryTime',
          transitTime: { '@type': 'QuantitativeValue', minValue: 0, maxValue: LONGEST_DELIVERY_DAYS, unitCode: 'DAY' },
        },
      })),
    },
  };
}

/** From the catalog down through the categories; the page itself comes last. */
export function catalogCrumbs(
  catalogTitle: string,
  path: readonly Category[],
): { name: string; path: string }[] {
  return [
    { name: catalogTitle, path: '/catalog' },
    ...path.map((category) => ({ name: category.name, path: categoryHref(category) })),
  ];
}
