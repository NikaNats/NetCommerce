import { describe, expect, it } from 'vitest';

import { visitorAddress } from '@/lib/api/visitor-address';
import { createTokenStore } from '@/lib/auth/token-store';

describe('visitorAddress', () => {
  it('takes the address our proxy added, not the one the visitor invented', () => {
    expect(visitorAddress('1.2.3.4, 203.0.113.9', 1)).toBe('203.0.113.9');
  });

  it('skips the CDN when there are two proxies', () => {
    expect(visitorAddress('1.2.3.4, 203.0.113.9, 198.51.100.1', 2)).toBe('203.0.113.9');
  });

  it('accepts IPv6', () => {
    expect(visitorAddress('2001:db8::1', 1)).toBe('2001:db8::1');
  });

  it.each([null, '', 'unknown', 'a\r\nb', '203.0.113.9:443'])('ignores %j', (value) => {
    expect(visitorAddress(value, 1)).toBeUndefined();
  });
});

it('token calls carry the extra headers', async () => {
  const sent: RequestInit[] = [];
  const store = createTokenStore({
    baseUrl: 'http://api',
    requestHeaders: async () => ({ 'X-Forwarded-For': '203.0.113.9' }),
    fetchImpl: async (_url, init) => {
      sent.push(init!);
      return Response.json({ access_token: 'a', refresh_token: 'r', expires_in: 300, refresh_expires_in: 1800, token_type: 'Bearer' });
    },
  });

  await store.exchangeAuthorizationCode({ code: 'c', codeVerifier: 'v', redirectUri: 'http://shop/callback' });
  await store.refresh();
  await store.logout();

  expect(sent).toHaveLength(3);
  for (const init of sent) expect(new Headers(init.headers).get('X-Forwarded-For')).toBe('203.0.113.9');
});
