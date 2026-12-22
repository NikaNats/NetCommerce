import { isIP } from 'node:net';

import { headers } from 'next/headers';

/**
 * Tells the API which visitor a server-side call is made for.
 *
 * Every call to the API comes from this server, so without this header the API
 * sees one IP address for all shoppers and counts them against one rate limit:
 * the sixth sign-in of a minute, anywhere in the country, was refused.
 *
 * The API believes the header only from private networks (ForwardedHeaders
 * in its configuration), which is where this server runs.
 */
export async function visitorAddressHeaders(): Promise<Record<string, string>> {
  const address = visitorAddress((await headers()).get('x-forwarded-for'));
  return address ? { 'X-Forwarded-For': address } : {};
}

/**
 * The visitor's address from an incoming X-Forwarded-For.
 *
 * Each proxy APPENDS the address it saw, and anything further left was sent by the
 * visitor and may be invented. So this counts from the right: one step for each proxy
 * of ours. TRUSTED_PROXY_HOPS is 1 for a single reverse proxy, 2 with a CDN in front.
 */
export function visitorAddress(
  forwardedFor: string | null,
  hops: number = Number(process.env.TRUSTED_PROXY_HOPS) || 1,
): string | undefined {
  const address = forwardedFor?.split(',').at(-hops)?.trim();
  return address && isIP(address) ? address : undefined;
}
