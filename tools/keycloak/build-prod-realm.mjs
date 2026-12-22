/**
 * Derives a production-safe Keycloak realm from the development realm JSON.
 *
 * The dev realm (src/NetCommerce.AppHost/realms/netcommerce-realm.json) ships
 * known user passwords, known client secrets, an ROPC test client and localhost
 * redirects. Importing it outside local dev creates known-credential
 * accounts. This produces a prod candidate with all of that removed:
 *
 *   - users[] dropped entirely (provisioned by the identity team instead)
 *   - client 'netcommerce-test' (direct-access grants) dropped
 *   - every remaining client secret replaced with MUST_BE_REPLACED
 *   - client 'netcommerce-swagger' (localhost redirects only) dropped
 *   - the web client redirects only to SHOP_ORIGIN
 *   - shoppers register themselves, but must confirm their email address first
 *     and choose a password of at least 10 characters
 *   - administrators sign in with a one-time code as well (parts/admin-second-factor.json);
 *     the token says so in its 'amr' claim, and the API refuses the admin role without it
 *
 * It then FAILS if any known-secret material or seeded credential survives,
 * so a future dev-realm addition cannot silently leak into prod output.
 *
 * Usage: SHOP_ORIGIN=https://shop.example.com node tools/keycloak/build-prod-realm.mjs
 * Writes: tools/keycloak/netcommerce-realm.prod.json
 */
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const devPath = join(here, '..', '..', 'src', 'NetCommerce.AppHost', 'realms', 'netcommerce-realm.json');
const outPath = join(here, 'netcommerce-realm.prod.json');

const realm = JSON.parse(readFileSync(devPath, 'utf8'));

// 1. No seeded users in prod. Ever.
delete realm.users;

// 2. No ROPC test client (password grants for a known secret), no localhost-only client.
const devOnlyClients = ['netcommerce-test', 'netcommerce-swagger'];
realm.clients = (realm.clients ?? []).filter((c) => !devOnlyClients.includes(c.clientId));

// 3. No usable secrets: every remaining client secret becomes an explicit
//    marker the deployment MUST replace.
for (const client of realm.clients) {
  if (client.secret != null) {
    client.secret = 'MUST_BE_REPLACED-via-secret-store';
  }
}

// 4. The web client may only return to the real shop.
const shopOrigin = process.env.SHOP_ORIGIN ?? 'https://must-be-replaced.example.com';
const web = realm.clients.find((c) => c.clientId === 'netcommerce-web');
web.redirectUris = [`${shopOrigin}/*`];
web.webOrigins = [shopOrigin];
web.attributes['post.logout.redirect.uris'] = `${shopOrigin}/*`;

// 5. Shoppers create their own accounts. Email verification keeps out accounts made
//    with someone else's address; it and password reset need a working mail server.
realm.registrationAllowed = true;
realm.verifyEmail = true;
realm.resetPasswordAllowed = true;
realm.passwordPolicy = 'length(10) and notUsername(undefined) and notEmail(undefined)';
realm.actionTokenGeneratedByUserLifespan = 3600; // the emailed links work for an hour
realm.smtpServer = {
  host: 'MUST_BE_REPLACED',
  port: '587',
  from: 'MUST_BE_REPLACED',
  fromDisplayName: 'NetCommerce',
  starttls: 'true',
  auth: 'true',
  user: 'MUST_BE_REPLACED',
  password: 'MUST_BE_REPLACED-via-secret-store',
};

// 6. Administrators need a second factor. The file holds Keycloak's own flows plus a copy of the
//    browser flow with the extra step: an import that brings flows must bring all of them.
Object.assign(realm, JSON.parse(readFileSync(join(here, 'parts/admin-second-factor.json'), 'utf8')));

const out = JSON.stringify(realm, null, 2) + '\n';
writeFileSync(outPath, out);

// 7. Verification gate: known-secret material must be gone from the OUTPUT.
const violations = [];
for (const pattern of [
  'Admin123!',
  'Customer123!',
  'Vendor123!',
  'netcommerce-api-secret',
  'netcommerce-service-secret',
  'test-secret-only-for-dev',
  '"users"',
  'localhost',
]) {
  if (out.includes(pattern)) violations.push(`surviving material: ${pattern}`);
}
if (/"directAccessGrantsEnabled"\s*:\s*true/.test(out)) {
  violations.push('a client still has directAccessGrantsEnabled=true');
}
if (!realm.defaultGroups?.includes('/Customers')) {
  violations.push('new accounts would not get the customer role (defaultGroups lacks /Customers)');
}
if (!out.includes('"default.reference.value": "otp"') || !out.includes('"oidc-amr-mapper"')) {
  violations.push('administrators could sign in without a second factor, or the token would not show it');
}

if (violations.length > 0) {
  console.error(`Prod realm verification FAILED:\n - ${violations.join('\n - ')}`);
  process.exit(1);
}

console.log(
  `Prod realm written to ${outPath} (users: 0, dev clients removed, secrets marked, email verification on).`,
);
