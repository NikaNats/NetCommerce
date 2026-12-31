/**
 * A stand-in for the .NET API, the sign-in page and the image storage: just enough of each to
 * look at the storefront and to test it in a browser. State lives in memory and is gone after a
 * restart. It accepts every sign-in, so it must never be reachable from outside this computer.
 *
 *   npm run demo   builds the storefront against it and starts both
 */
import { randomUUID } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { createServer } from 'node:http';

import { categories, products } from './catalog.mjs';

const PORT = Number(process.env.DEMO_API_PORT ?? 5099);
const ORIGIN = `http://localhost:${PORT}`;
const VIEWS = 3;
const FLAT_DELIVERY = 8;
const COUPON = 'DEMO10';

const CUSTOMER = { user_id: 'demo', username: 'demo@example.com', name: 'დემო მყიდველი', email: 'demo@example.com' };
/** DEMO_ROLE=admin also opens the shop administration, for looking only. */
const ROLES = process.env.DEMO_ROLE === 'admin' ? ['customer', 'admin'] : ['customer'];
let basket = [];
const orders = [];

const imageUrl = (product, view) => `${ORIGIN}/images/${product.photo}-${view}.webp`;
const categoryOf = (product) => categories.find(({ id }) => id === product.categoryId);

const listItem = (product) => ({
  id: product.id, name: product.name, sku: product.sku, price: product.price, currency: 'GEL',
  status: 'Published', slug: product.slug, categoryId: product.categoryId, categoryName: categoryOf(product).name,
  primaryImageUrl: imageUrl(product, 0), secondaryImageUrl: imageUrl(product, 1),
});
const details = (product) => ({
  id: product.id, name: product.name, description: product.description, sku: product.sku, price: product.price,
  currency: 'GEL', categoryId: product.categoryId, categoryName: categoryOf(product).name, status: 'Published',
  slug: product.slug, seoTitle: null, seoDescription: null,
  attributes: product.attributes ?? [],
  images: Array.from({ length: VIEWS }, (_, view) => ({
    id: `${product.slug}-${view}`, url: imageUrl(product, view), displayOrder: view, isPrimary: view === 0,
  })),
});
const stockOf = (product) => ({
  id: product.id, productId: product.id, sku: product.sku, quantity: product.stock, reservedQuantity: 0,
  availableQuantity: product.stock, lowStockThreshold: 5, isLowStock: product.stock <= 5,
  lastUpdatedAt: new Date().toISOString(),
});

/** Georgian and Latin spelling alike, without the last vowel: "სკამი", "skami" and "skamebi" are "skam". */
const LATIN = Object.fromEntries([...'აბგდევზთიკლმნოპჟრსტუფქღყშჩცძწჭხჯჰ'].map((letter, at) => [letter, [...'abgdevztiklmnopjrstupkgkscczcckjh'][at]]));
const plain = (text) =>
  text.toLowerCase().replace(/[ა-ჰ]/g, (letter) => LATIN[letter] ?? letter)
    .replace(/sh/g, 's').replace(/ch|ts/g, 'c').replace(/dz/g, 'z').replace(/zh/g, 'j').replace(/gh/g, 'g').replace(/kh/g, 'k')
    .replace(/f/g, 'p').replace(/[qxy]/g, 'k').replace(/w/g, 'c');
const stem = (word) => (word.length > 4 ? word.replace(/(ebis|ebi|is|it|i|a|e)$/, '') : word);

function search(query) {
  const words = plain(query.get('searchTerm') ?? '').split(/\s+/).filter(Boolean).map(stem);
  const categoryId = query.get('categoryId');
  const wanted = categoryId && [categoryId, ...categories.filter((c) => c.parentCategoryId === categoryId).map((c) => c.id)];
  const min = Number(query.get('minPrice') ?? 0);
  const max = Number(query.get('maxPrice') ?? Infinity);
  const found = products.filter((product) => {
    const text = plain(`${product.name} ${product.sku} ${product.slug} ${categoryOf(product).name}`);
    return (
      words.every((word) => text.includes(word)) &&
      (!wanted || wanted.includes(product.categoryId)) &&
      product.price >= min && product.price <= max
    );
  });
  const sorts = {
    newest: () => found.reverse(),
    'price-asc': () => found.sort((a, b) => a.price - b.price),
    'price-desc': () => found.sort((a, b) => b.price - a.price),
  };
  sorts[query.get('sort')]?.();
  const page = Number(query.get('page') ?? 1);
  const pageSize = Number(query.get('pageSize') ?? 20);
  return paged(found.map(listItem), page, pageSize);
}

function paged(items, page, pageSize) {
  const totalPages = Math.ceil(items.length / pageSize);
  return {
    items: items.slice((page - 1) * pageSize, page * pageSize),
    pagination: {
      page, pageSize, totalCount: items.length, totalPages, hasPreviousPage: page > 1, hasNextPage: page < totalPages,
    },
  };
}

const cents = (amount) => Math.round(amount * 100);
function basketDto() {
  const now = new Date().toISOString();
  const items = basket.map(({ productId, quantity }) => {
    const product = products.find(({ id }) => id === productId);
    return {
      productId, quantity, productName: product.name, sku: product.sku, price: product.price, currency: 'GEL',
      imageUrl: imageUrl(product, 0),
    };
  });
  return {
    customerId: CUSTOMER.user_id, items, createdAt: now, lastUpdatedAt: now, currency: items.length ? 'GEL' : null,
    totalPrice: items.reduce((sum, item) => sum + cents(item.price) * item.quantity, 0) / 100,
  };
}

function quote({ items, couponCode }) {
  if (couponCode && couponCode !== COUPON) throw problem(400, 'Order.CouponUnknown');
  const goods = items.reduce((sum, { productId, quantity }) => sum + cents(products.find(({ id }) => id === productId).price) * quantity, 0);
  const discount = couponCode ? Math.round(goods / 10) : 0;
  return {
    shippingAmount: FLAT_DELIVERY, taxAmount: 0, discountAmount: discount / 100,
    totalAmount: (goods - discount) / 100 + FLAT_DELIVERY, currency: 'GEL',
  };
}

function placeOrder(body) {
  const { totalAmount } = quote(body);
  if (cents(body.expectedTotal) !== cents(totalAmount)) throw problem(409, 'Order.TotalChanged');
  const order = {
    id: randomUUID(), orderNumber: `DEMO-${1001 + orders.length}`, status: 0, createdAt: new Date().toISOString(),
    totalAmount, shippingAmount: FLAT_DELIVERY, taxAmount: 0, currency: 'GEL', itemCount: body.items.length,
    customerName: body.customerName,
    items: body.items.map(({ productId, quantity }) => {
      const product = products.find(({ id }) => id === productId);
      return { productId, quantity, title: product.name, unitPrice: product.price };
    }),
  };
  orders.unshift(order);
  return { id: order.id };
}

const problem = (status, code) => Object.assign(new Error(code), { status, code });
const tokens = () => ({
  access_token: 'demo', refresh_token: 'demo', token_type: 'Bearer', expires_in: 3600, refresh_expires_in: 28800,
});

/** [method, path, handler]. A `!` before the path needs a signed-in shopper. */
const routes = [
  ['GET', '/api/v1/products', ({ query }) => search(query)],
  ['GET', '/api/v1/products/slug/:slug', ({ slug }) => details(found(products.find((p) => p.slug === slug)))],
  ['GET', '/api/v1/products/:id', ({ id }) => details(found(products.find((p) => p.id === id)))],
  ['GET', '/api/v1/categories/', () => categories.map(({ imageFile, ...category }) => ({
    ...category, imageUrl: imageFile && `${ORIGIN}/images/${imageFile}`,
  }))],
  ['GET', '/api/v1/inventory/products', ({ query }) => products.filter((p) => query.getAll('id').includes(p.id)).map(stockOf)
    .map(({ productId, availableQuantity, isLowStock }) => ({ productId, availableQuantity, isLowStock }))],
  ['GET', '/api/v1/inventory/product/:id', ({ id }) => stockOf(found(products.find((p) => p.id === id)))],
  ['GET', '/api/v1/shop', () => ({
    vatRegistered: false, deliveryCountries: ['GE'], retentionYears: 6,
    seller: {
      legalName: 'შპს დემო მაღაზია', identificationNumber: '000000000', address: 'დემო ქუჩა 1, თბილისი',
      email: 'demo@example.com', phone: '+995 000 00 00 00',
    },
  })],
  ['POST', '/api/v1/auth/token', tokens],
  ['POST', '/api/v1/auth/refresh', tokens],
  ['POST', '/api/v1/auth/logout', () => null],
  ['GET', '!/api/v1/auth/session', () => ({ ...CUSTOMER, realm_roles: ROLES, client_roles: [] })],
  ['GET', '!/api/v1/basket', basketDto],
  ['DELETE', '!/api/v1/basket', () => void (basket = [])],
  ['POST', '!/api/v1/basket/items', ({ body }) => {
    found(products.find((p) => p.id === body.productId));
    const line = basket.find((item) => item.productId === body.productId);
    if (line) line.quantity += body.quantity;
    else basket.push({ productId: body.productId, quantity: body.quantity });
    return basketDto();
  }],
  ['PUT', '!/api/v1/basket/items/:id', ({ id, body }) => {
    found(basket.find((item) => item.productId === id)).quantity = body.quantity;
    return basketDto();
  }],
  ['DELETE', '!/api/v1/basket/items/:id', ({ id }) => {
    basket = basket.filter((item) => item.productId !== id);
    return basketDto();
  }],
  ['POST', '!/api/v1/orders/quote', ({ body }) => quote(body)],
  ['POST', '!/api/v1/orders', ({ body }) => placeOrder(body)],
  ['GET', '!/api/v1/orders', ({ query }) => paged(orders, Number(query.get('page') ?? 1), 20)],
  ['GET', '!/api/v1/orders/:id', ({ id }) => found(orders.find((order) => order.id === id))],
  ['DELETE', '!/api/v1/orders/:id', ({ id, query }) => {
    const order = found(orders.find((o) => o.id === id));
    Object.assign(order, { status: 6, cancelledAt: new Date().toISOString(), cancellationReason: query.get('reason') });
    return { id, message: '' };
  }],
  ['GET', '!/api/admin/shop/orders', ({ query }) => paged(orders, Number(query.get('page') ?? 1), 20)],
  ['GET', '!/api/admin/shop/orders/:id', ({ id }) => ({
    order: found(orders.find((order) => order.id === id)), customerName: CUSTOMER.name, customerEmail: CUSTOMER.email,
    shippingAddress: { recipientName: CUSTOMER.name, street: 'დემო ქუჩა 1', city: 'თბილისი', country: 'GE' },
    refunds: [], refundableShipping: FLAT_DELIVERY,
  })],
  ['GET', '!/api/admin/shop/products', ({ query }) => paged(products.map(listItem), Number(query.get('page') ?? 1), 20)],
  ['GET', '!/api/admin/shop/products/:id', ({ id }) => details(found(products.find((p) => p.id === id)))],
  ['GET', '!/api/admin/shop/turnover', () => ({
    amount: 0, currency: 'GEL', vatRegistered: false, warningAmount: 80000, registrationAmount: 100000,
  })],
  // Only here: lets a test start without what the previous one left behind.
  ['POST', '/demo/reset', () => { basket = []; orders.length = 0; return null; }],
  ['POST', '/demo/orders', ({ body }) => {
    basket = [];
    return placeOrder({ customerName: CUSTOMER.name, expectedTotal: quote(body).totalAmount, ...body });
  }],
].map(([method, path, handler]) => ({
  method, handler, signedIn: path.startsWith('!'),
  pattern: new RegExp(`^${path.replace('!', '').replace(/:(\w+)/g, '(?<$1>[^/]+)')}$`),
}));

function found(value) {
  if (value === undefined) throw problem(404, 'NotFound');
  return value;
}

/** Rendered 3D models made for this demo, so nobody else's photos or products are in it. */
const PHOTOS = new Set([
  ...products.flatMap(({ photo }) => [0, 1, 2].map((view) => `${photo}-${view}.webp`)),
  ...categories.flatMap(({ imageFile }) => imageFile ?? []),
]);
const picture = (name) => readFile(new URL(`photos/${found(PHOTOS.has(name) ? name : undefined)}`, import.meta.url));

async function readBody(request) {
  let text = '';
  for await (const chunk of request) text += chunk;
  return text ? JSON.parse(text) : {};
}

createServer(async (request, response) => {
  const url = new URL(request.url, ORIGIN);
  const send = (status, body, type = 'application/json') => {
    response.writeHead(status, { 'content-type': type }).end(body);
  };
  try {
    if (url.pathname.startsWith('/images/')) {
      return send(200, await picture(url.pathname.slice('/images/'.length)), 'image/webp');
    }
    // The sign-in page: everyone is the demo shopper.
    if (url.pathname.endsWith('/protocol/openid-connect/auth')) {
      const back = new URL(url.searchParams.get('redirect_uri'));
      back.search = new URLSearchParams({ code: 'demo', state: url.searchParams.get('state') });
      return response.writeHead(302, { location: back.href }).end();
    }
    for (const { method, pattern, handler, signedIn } of routes) {
      const match = method === request.method && pattern.exec(url.pathname);
      if (!match) continue;
      if (signedIn && !request.headers.authorization) throw problem(401, 'Unauthorized');
      const body = method === 'GET' ? undefined : await readBody(request);
      const answer = handler({ ...match.groups, query: url.searchParams, body });
      return answer == null ? response.writeHead(204).end() : send(200, JSON.stringify(answer));
    }
    throw problem(404, 'NotFound');
  } catch (cause) {
    if (!cause.status) console.error('[demo]', request.method, url.pathname, cause);
    send(cause.status ?? 500, JSON.stringify({ code: cause.code, detail: cause.message }), 'application/problem+json');
  }
}).listen(PORT, '127.0.0.1', () => console.log(`demo API on ${ORIGIN}`));
