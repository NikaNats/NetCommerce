/** The seller behind the shop. The law requires these on the legal pages. */
export interface ShopDetails {
  legalName: string;
  address: string;
  email: string;
  phone: string;
}

/** A missing value is shown as such: an invented one would be a false legal statement. */
export function shopDetails(env: NodeJS.ProcessEnv = process.env): ShopDetails {
  const value = (name: string) => env[name]?.trim() || `[${name} is not set]`;
  return {
    legalName: value('SHOP_LEGAL_NAME'),
    address: value('SHOP_ADDRESS'),
    email: value('SHOP_EMAIL'),
    phone: value('SHOP_PHONE'),
  };
}
