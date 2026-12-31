/** What the storefront needs to talk to demo/api.mjs. */
const api = `http://localhost:${process.env.DEMO_API_PORT ?? 5099}`;
export const PORT = Number(process.env.DEMO_PORT ?? 3100);

export const demoEnv = {
  ...process.env,
  DEMO: '1',
  API_BASE_URL: api,
  KEYCLOAK_BASE_URL: api,
  KEYCLOAK_REALM: 'netcommerce',
  KEYCLOAK_CLIENT_ID: 'netcommerce-web',
  STORAGE_ORIGIN: api,
  PUBLIC_ORIGIN: `http://localhost:${PORT}`,
  REALTIME_HUB_SIGNING_KEY: 'demo-only-demo-only-demo-only-demo-only-1234',
  // Not a real account: the form is shown, and Stripe refuses every payment.
  STRIPE_PUBLISHABLE_KEY: 'pk_test_demo',
};
