# API Reference

Complete reference for all REST endpoints in NetCommerce. All versioned endpoints use URL-based versioning at `/api/v1/`. Admin endpoints are unversioned at `/api/admin/`.

## Authentication

All authenticated endpoints require a Bearer JWT token in the `Authorization` header, obtained via the `/api/v1/auth/token` endpoint or directly from Keycloak.

### Authorization Policies

| Policy | Description | Required Role |
|---|---|---|
| `AllowAnonymous` | No authentication required | — |
| `RequireAuthorization` | Any authenticated user | Any valid JWT |
| `CustomerOnly` | Customer role required | `customer` realm role |
| `VendorOnly` | Vendor or administrator | `vendor` or `admin` realm role |
| `AdminOnly` | Administrator role required | `admin` realm role |
| `AdminElevated` | Dangerous admin work | `admin` + `X-Admin-Api-Key` + a recent sign-in |

### Rate Limiting

| Policy | Scope | Limit |
|---|---|---|
| `PerUser` | Authenticated user | Standard rate per user |
| `AuthStrict` | Code exchange | Strict rate for signing in |
| `AuthSession` | Refresh, revoke, logout | Room for the regular token refresh |
| `AdminStrict` | Admin endpoints | Strict rate for admin operations |

---

## Catalog Module

### Products

Base path: `/api/v1/products`

#### GET /api/v1/products/{id}

Retrieve a product by ID.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `ProductDto`

---

#### GET /api/v1/products/slug/{slug}

Retrieve a product by URL slug.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `slug` | `string` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `ProductDto`

---

#### GET /api/v1/products

List products with filtering and pagination.

| Parameter | Type | Source | Required | Default |
|---|---|---|---|---|
| `searchTerm` | `string` | Query | No | — |
| `categoryId` | `Guid` (also lists its subcategories) | Query | No | — |
| `minPrice` | `decimal` | Query | No | — |
| `maxPrice` | `decimal` | Query | No | — |
| `page` | `int` | Query | No | 1 |
| `pageSize` | `int` | Query | No | 20 |
| `sort` | `newest`, `price-asc`, `price-desc` | Query | No | best match, then name |

`searchTerm` finds a product by name, description or SKU. It accepts Georgian, Georgian typed in Latin letters
(`yursasmeni`), English words for common items (`headphones`) and, when nothing matches exactly, a word with a typing
mistake. An exact SKU comes first.

**Auth:** AllowAnonymous

**Response:** `200 OK` — `PaginatedResponse<ProductListItemDto>`

```json
{
  "items": [...],
  "paginationMetadata": {
    "page": 1,
    "pageSize": 20,
    "totalCount": 150,
    "totalPages": 8,
    "hasPreviousPage": false,
    "hasNextPage": true
  }
}
```

---

#### POST /api/v1/products

Create a new product.

**Auth:** VendorOnly

**Request Body:** `CreateProductCommand`

```json
{
  "name": "Premium Widget",
  "description": "High-quality widget",
  "sku": "WDG-001",
  "price": 49.99,
  "currency": "GEL",
  "categoryId": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

The address (`slug`) is made from the name and the SKU. Georgian letters are romanized.

**Response:** `201 Created` with `{"id":"..."}` and a Location header

---

#### PUT /api/v1/products/{id}

Update an existing product.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** VendorOnly

**Request Body:** `UpdateProductCommand`

**Response:** `204 No Content`

---

#### PATCH /api/v1/products/{id}/price

Update product price. Uses `application/merge-patch+json` content type.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** VendorOnly

**Request Body:**

```json
{
  "amount": 39.99,
  "currency": "GEL"
}
```

**Response:** `204 No Content`

---

#### POST /api/v1/products/{id}/publish

Publish a draft product.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** VendorOnly

**Response:** `204 No Content`

---

#### POST /api/v1/products/{id}/images

Add an image to a product.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** VendorOnly

**Request Body:**

```json
{
  "imageKey": "products/wdg-001-main.jpg",
  "displayOrder": 1,
  "isPrimary": true
}
```

**Response:** `201 Created`

---

#### DELETE /api/v1/products/{id}

Archive (soft delete) a product.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** VendorOnly

**Response:** `204 No Content`

---

### Categories

Base path: `/api/v1/categories`

#### GET /api/v1/categories

List all categories.

**Auth:** AllowAnonymous

**Response:** `200 OK` — `CategoryDto[]`

---

#### GET /api/v1/categories/{id}

Get category by ID.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `CategoryDto`

---

#### GET /api/v1/categories/slug/{slug}

Get category by slug.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `slug` | `string` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `CategoryDto`

---

#### GET /api/v1/categories/{id}/children

Get child categories.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `CategoryDto[]`

---

#### POST /api/v1/categories

Create a category.

**Auth:** VendorOnly

**Request Body:** `CreateCategoryCommand`

```json
{
  "name": "Desks",
  "description": "Solid wood desks",
  "parentCategoryId": null,
  "displayOrder": 1
}
```

**Response:** `422` when the name has no letter or digit to make an address from; otherwise `201 Created` with `{"id":"..."}`

---

#### PUT /api/v1/categories/{id}

Update a category.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** AdminOnly, because a category belongs to the whole shop

**Response:** `204 No Content`

---

#### DELETE /api/v1/categories/{id}

Delete a category.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Auth:** AdminOnly, because a category belongs to the whole shop

**Response:** `204 No Content`

---

## Basket Module

Base path: `/api/v1/basket`

All basket endpoints require authorization and apply per-user rate limiting.

#### GET /api/v1/basket

Get the current user's shopping basket.

**Auth:** RequireAuthorization

**Response:** `200 OK` — `BasketDto`

---

#### POST /api/v1/basket/items

Add an item to the basket.

**Auth:** RequireAuthorization

**Request Body:**

```json
{
  "productId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "quantity": 2
}
```

The name, price and photo come from the catalog. Anything else in the request is ignored.

**Response:** `200 OK` — `BasketDto`. `404` when the product is not for sale

---

#### PUT /api/v1/basket/items/{productId}

Update item quantity.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `productId` | `Guid` | Route | Yes |

**Auth:** RequireAuthorization

**Request Body:**

```json
{
  "quantity": 3
}
```

**Response:** `200 OK`

---

#### DELETE /api/v1/basket/items/{productId}

Remove an item from the basket.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `productId` | `Guid` | Route | Yes |

**Auth:** RequireAuthorization

**Response:** `200 OK`

---

#### DELETE /api/v1/basket

Clear the entire basket.

**Auth:** RequireAuthorization

**Response:** `204 No Content`

---

## Ordering Module

Base path: `/api/v1/orders`

#### POST /api/v1/orders

Create a new order. Requires an idempotency key to prevent duplicate submissions.

| Header | Type | Required |
|---|---|---|
| `X-Idempotency-Key` | `Guid` | Yes |

**Auth:** CustomerOnly + PerUser rate limit

**Request Body:** `CreateOrderCommand`

**Response:** `202 Accepted` — Order ID

The `IdempotencyFilter` validates the header is present and is a valid GUID. The key is injected into the `CreateOrderCommand` for duplicate detection.

An order holds stock before it is paid, so it is refused when:

| Code | Status | Reason |
|---|---|---|
| `Payment.CardNotSaved` | `422` | `paymentMethod` is not a card that this customer saved through `POST /api/v1/payments/setup-intents` |
| `Payment.CardCheckUnavailable` | `503` | Stripe did not answer. Try again |
| `Order.QuantityTooLarge` | `422` | More than 99 pieces of one product |
| `Order.TooManyUnpaid` | `409` | The customer already has 5 unpaid orders |

---

#### GET /api/v1/shop

Who sells, where the shop delivers, and whether it is a VAT payer. The storefront builds its legal pages from this.

**Auth:** None

**Response:** `200 OK` — `vatRegistered`, `deliveryCountries` (ISO codes), `retentionYears`, `seller`

---

#### GET /api/admin/shop/turnover

What customers paid in the last 12 months, less refunds, next to the VAT registration limit.

**Auth:** AdminOnly

**Response:** `200 OK` — `amount`, `warningAmount`, `registrationAmount`, `currency`

---

#### GET /api/v1/orders/manual-intervention

List orders requiring manual intervention (saga state = `ManualInterventionRequired`).

**Auth:** AdminOnly

**Response:** `200 OK` — Order list

---

## Inventory Module

Base path: `/api/v1/inventory`

#### GET /api/v1/inventory/product/{productId}

Get stock information for a product.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `productId` | `Guid` | Route | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — `StockDto`

---

#### GET /api/v1/inventory/products?id={productId}&id={productId}

Get the availability of up to 100 products at once. A product without a stock record is left out.

**Auth:** AllowAnonymous

**Response:** `200 OK` — `ProductAvailabilityDto[]`: `productId`, `availableQuantity`, `isLowStock`

---

#### GET /api/v1/inventory/low-stock

List items below their low-stock threshold.

**Auth:** AdminOnly

**Response:** `200 OK` — `StockDto[]`

---

#### POST /api/v1/inventory

Create a stock entry.

**Auth:** VendorOnly. A vendor can do this only for their own products; for any other product the answer is `404`

**Request Body:**

```json
{
  "productId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "sku": "WDG-001",
  "initialQuantity": 100,
  "lowStockThreshold": 10,
  "warehouseLocation": "Warehouse A, Shelf 3"
}
```

**Response:** `201 Created`

---

#### PATCH /api/v1/inventory/{stockId}/quantity

Adjust stock quantity.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `stockId` | `Guid` | Route | Yes |

**Auth:** VendorOnly. A vendor can do this only for their own products; for any other product the answer is `404`

**Request Body:**

```json
{
  "quantityDelta": 50,
  "reason": "Restocking shipment received"
}
```

**Response:** `204 No Content`

---

#### POST /api/v1/inventory/reserve

Reserve stock for an order.

**Auth:** AdminOnly

**Request Body:** `ReserveStockCommand`

**Response:** `200 OK` — the id of the reservation

---

#### POST /api/v1/inventory/products/{productId}/reservations/{reservationId}/confirm

Confirm a stock reservation (permanent deduction).

| Parameter | Type | Source | Required |
|---|---|---|---|
| `productId` | `Guid` | Route | Yes |
| `reservationId` | `Guid` | Route | Yes |

**Auth:** AdminOnly

**Response:** `204 No Content`

---

#### POST /api/v1/inventory/products/{productId}/reservations/{reservationId}/release

Release a stock reservation.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `productId` | `Guid` | Route | Yes |
| `reservationId` | `Guid` | Route | Yes |

**Auth:** AdminOnly

**Response:** `204 No Content`

---

## Media Module

Base path: `/api/v1/media`

#### GET /api/v1/media/upload-url

Generate a presigned upload URL.

| Parameter | Type | Source | Required | Default |
|---|---|---|---|---|
| `fileName` | `string` | Query | Yes | — |
| `contentType` | `string` | Query | Yes | — |
| `folder` | `string` | Query | No | `products` |
| `expiryMinutes` | `int` | Query | No | 15 |

**Auth:** VendorOnly

**Response:** `200 OK` — Presigned URL string. With Azure storage always `422` (`Storage.PresignedUrl.NotSupported`): an Azure link cannot fix the type of the stored file, so use `POST /api/v1/media/upload`.

---

#### POST /api/v1/media/upload

Upload a file directly.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `file` | `IFormFile` | Form | Yes |
| `folder` | `string` | Query | No |

**Auth:** VendorOnly (DisableAntiforgery)

**Constraints:**
- Maximum file size: 10 MB
- Allowed types: `image/jpeg`, `image/png`, `image/webp`, `image/gif`

**Response:** `201 Created` — Upload result with blob key

---

#### DELETE /api/v1/media

Delete a media file.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `key` | `string` | Query | Yes |

**Auth:** AdminOnly

**Response:** `204 No Content`

---

#### GET /api/v1/media/url

Get a public URL for a media file.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `key` | `string` | Query | Yes |

**Auth:** AllowAnonymous

**Response:** `200 OK` — URL string

---

## Auth Module

Base path: `/api/v1/auth`

BFF (Backend-for-Frontend) endpoints for Keycloak token management. All token operations are proxied through the API to avoid exposing Keycloak directly.

#### POST /api/v1/auth/token

Exchange credentials for tokens.

**Auth:** AllowAnonymous + AuthStrict rate limit

**Request Body:**

```json
{
  "grantType": "authorization_code",
  "code": "auth-code-from-redirect",
  "codeVerifier": "pkce-verifier",
  "redirectUri": "https://app.example.com/callback",
  "clientId": "netcommerce-web"
}
```

**Supported Grant Types:**
- `authorization_code` — PKCE-based code exchange (recommended)
- `client_credentials` — service-to-service authentication
- `password` — **rejected** (ROPC disabled for security)

**Response:** `200 OK` — Token response from Keycloak

---

#### POST /api/v1/auth/refresh

Refresh an access token.

**Auth:** AllowAnonymous + AuthSession rate limit

**Request Body:**

```json
{
  "refreshToken": "refresh-token-value"
}
```

**Response:** `200 OK` — New token pair

---

#### POST /api/v1/auth/revoke

Revoke a token.

**Auth:** AllowAnonymous + AuthSession rate limit

**Request Body:**

```json
{
  "token": "token-to-revoke",
  "tokenTypeHint": "refresh_token"
}
```

**Response:** `200 OK`

---

#### POST /api/v1/auth/logout

Logout and revoke refresh token.

**Auth:** AllowAnonymous + AuthSession rate limit

**Request Body:**

```json
{
  "refreshToken": "refresh-token-value"
}
```

**Response:** `200 OK`

---

#### GET /api/v1/auth/session

Get current session information.

**Auth:** RequireAuthorization

**Response:** `200 OK`

```json
{
  "userId": "user-uuid",
  "username": "john.doe",
  "email": "john@example.com",
  "realmRoles": ["customer"],
  "clientRoles": [],
  "tenantId": "tenant-uuid",
  "tokenExpiresAt": "2025-01-01T12:00:00Z",
  "authenticatedAt": "2025-01-01T11:00:00Z",
  "sessionState": "active"
}
```

---

## Webhook Module

Base path: `/api/webhooks`

#### POST /api/webhooks/stripe

Process Stripe webhook events. See [WEBHOOK_REFERENCE.md](WEBHOOK_REFERENCE.md) for the complete webhook specification.

**Auth:** AllowAnonymous + DisableAntiforgery (signature-verified)

**Response:** `200 OK` — `{ status: "processed", eventId: "evt_..." }`

---

## Admin Module

All admin endpoints require `AdminElevated` authorization and `AdminStrict` rate limiting.

### Dead Letter Queue

Base path: `/api/admin/dlq`

#### GET /api/admin/dlq

List dead-lettered messages.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `limit` | `int` | Query | No |
| `offset` | `int` | Query | No |
| `type` | `string` | Query | No |

**Response:** `200 OK` — Dead letter message list

---

#### POST /api/admin/dlq/{id}/replay

Replay a dead-lettered message.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Response:** `200 OK`

---

#### DELETE /api/admin/dlq/{id}

Discard a dead-lettered message.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `id` | `Guid` | Route | Yes |

**Response:** `200 OK`

---

#### POST /api/admin/dlq/bulk-replay

Bulk replay dead-lettered messages.

**Request Body:**

```json
{
  "messageTypeFilter": "ProcessExternalPaymentConfirmation",
  "limit": 200
}
```

**Response:** `200 OK`

---

### Finance Administration

Base path: `/api/admin/finance`

#### GET /api/admin/finance/reconciliation-sessions

List reconciliation sessions.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `startDate` | `DateTime` | Query | No |
| `endDate` | `DateTime` | Query | No |
| `status` | `ReconciliationStatus` | Query | No |
| `page` | `int` | Query | No |
| `pageSize` | `int` | Query | No |

**Response:** `200 OK` — Paginated reconciliation sessions

---

#### GET /api/admin/finance/reconciliation-sessions/{sessionId}

Get reconciliation session details.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `sessionId` | `Guid` | Route | Yes |

**Response:** `200 OK` — Session with discrepancies

---

#### POST /api/admin/finance/reconciliation-sessions/trigger

Trigger a manual reconciliation.

**Request Body:**

```json
{
  "date": "2025-01-15"
}
```

**Response:** `202 Accepted`

---

#### POST /api/admin/finance/discrepancies/resolve

Resolve a reconciliation discrepancy.

**Request Body:**

```json
{
  "sessionId": "session-guid",
  "externalTxnId": "pi_xxx",
  "action": "AcceptDiscrepancy",
  "reason": "Timing difference, resolved on next day"
}
```

**Actions:** `CreateShadowOrder`, `RefundGhostCharge`, `AcceptDiscrepancy`, `InvestigateFurther`

**Response:** `200 OK`

---

#### GET /api/admin/finance/alerts/mismatched-sessions

Get sessions with unresolved discrepancies.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `since` | `DateTime` | Query | No |

**Response:** `200 OK`

---

### Order Recovery

Base path: `/api/admin/orders`

#### POST /api/admin/orders/{orderId}/force-complete

Force-complete a stuck saga.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `orderId` | `Guid` | Route | Yes |

**Request Body:**

```json
{
  "reason": "Manual verification confirmed payment received",
  "notes": "Stripe dashboard shows successful charge"
}
```

**Response:** `200 OK`

---

#### POST /api/admin/orders/{orderId}/override-payment-status

Override payment status for a stuck order.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `orderId` | `Guid` | Route | Yes |

**Request Body:**

```json
{
  "paymentStatus": "Succeeded",
  "stripeChargeId": "ch_xxx",
  "reason": "Webhook delivery delayed, manual verification"
}
```

**Response:** `200 OK`

---

#### POST /api/admin/orders/{orderId}/force-cancel

Force-cancel an order with optional refund.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `orderId` | `Guid` | Route | Yes |

**Request Body:**

```json
{
  "reason": "Customer requested cancellation after timeout",
  "refundAmount": 49.99,
  "notifyCustomer": true
}
```

**Response:** `200 OK`

---

#### POST /api/admin/orders/{orderId}/retry-step

Retry a specific saga step.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `orderId` | `Guid` | Route | Yes |

**Request Body:**

```json
{
  "step": "ProcessingPayment"
}
```

**Response:** `200 OK`

---

#### GET /api/admin/orders/{orderId}/saga-details

Get full saga state for an order.

| Parameter | Type | Source | Required |
|---|---|---|---|
| `orderId` | `Guid` | Route | Yes |

**Response:** `200 OK` — Full saga state including all tracking flags

---

#### POST /api/admin/orders/bulk-retry-stuck

Bulk retry stuck sagas in a specific state.

**Request Body:**

```json
{
  "sagaState": "ProcessingPayment",
  "maxOrdersToRetry": 100
}
```

**Response:** `200 OK`

---

## Error Responses

All endpoints return RFC 9457 Problem Details for errors:

```json
{
  "type": "https://netcommerce.io/problems/order-couponunknown",
  "title": "CouponUnknown",
  "status": 422,
  "detail": "There is no such coupon.",
  "code": "Order.CouponUnknown",
  "traceId": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

`code` names the failure and does not change. Show your own text for it: `detail` is English and meant
for developers.

### Order error codes

| `code` | Status | Meaning |
|---|---|---|
| `Order.CouponUnknown` | 422 | There is no such coupon |
| `Order.CouponFirstOrderOnly` | 422 | The coupon is only for a first order |
| `Order.DestinationInvalid` | 422 | `country` is not an ISO 3166 code |
| `Order.DestinationUnsupported` | 422 | The shop does not deliver there |
| `Order.ShippingUnavailable` | 422 | The delivery price could not be calculated |
| `Order.PriceChanged` | 409 | An item no longer costs its `expectedPrice` |
| `Order.TotalChanged` | 409 | The total differs from `expectedTotal` |
| `Product.NotFound` | 404 | An item is no longer in the catalog |

### Standard Error Codes

| Status | Type | Description |
|---|---|---|
| 400 | Bad Request | Malformed request |
| 401 | Unauthorized | Missing or invalid JWT |
| 403 | Forbidden | Insufficient role/permissions |
| 404 | Not Found | Resource does not exist |
| 409 | Conflict | Concurrency conflict (stale xmin) |
| 422 | Validation Error | Business rule violation |
| 429 | Too Many Requests | Rate limit exceeded. `Retry-After` says how many seconds to wait |
| 500 | Internal Error | Unexpected server error |

## Health Endpoints

| Endpoint | Purpose |
|---|---|
| `GET /health/ready` | Readiness probe (all dependencies available) |
| `GET /health/live` | Liveness probe (process running) |

## Real-Time

| Endpoint | Protocol | Purpose |
|---|---|---|
| `/api/messages` | SignalR WebSocket | Order status notifications |

## Related Documentation

- [Webhook Reference](WEBHOOK_REFERENCE.md) — Stripe webhook specification
- [Architecture](ARCHITECTURE.md) — endpoint organization
- [Security](SECURITY.md) — authentication and rate limiting
