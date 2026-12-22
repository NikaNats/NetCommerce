/**
 * Facts about the shop, from GET /api/v1/shop: the site shows what the API applies, so a
 * price note or a legal page cannot disagree with how orders are really charged.
 */
export interface Shop {
  /** Prices include VAT. While false the site must not mention VAT. */
  vatRegistered: boolean;
  /** ISO codes of the countries orders can be sent to. */
  deliveryCountries: string[];
  /** Calendar years that closed orders keep personal data. */
  retentionYears: number;
  seller: Seller;
}

/** The company behind the shop. The law requires these on the legal pages. */
export interface Seller {
  legalName: string;
  identificationNumber: string;
  address: string;
  email: string;
  phone: string;
}

/** What the legal texts are written from. */
export interface ShopDetails extends Seller {
  vatRegistered: boolean;
  retentionYears: number;
  /** Country names in the language of the page. */
  deliveryCountries: string;
}

/** A missing value is shown as such: an invented one would be a false legal statement. */
export function shopDetails(shop: Shop, countryName: (code: string) => string): ShopDetails {
  const value = (name: keyof Seller) => shop.seller[name].trim() || `[${name} is not set]`;
  return {
    legalName: value('legalName'),
    identificationNumber: value('identificationNumber'),
    address: value('address'),
    email: value('email'),
    phone: value('phone'),
    vatRegistered: shop.vatRegistered,
    retentionYears: shop.retentionYears,
    deliveryCountries: shop.deliveryCountries.map(countryName).join(', '),
  };
}
