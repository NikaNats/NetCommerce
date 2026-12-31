# Security

Security architecture, authentication, authorization, data protection, and hardening measures in NetCommerce.

## Authentication

### Zero-Trust Identity Mesh

NetCommerce implements a Zero-Trust authentication model via the `ZeroTrustAuthenticationExtensions` in `NetCommerce.Kernel.Security`. Every request is validated — no implicit trust based on network location.

**Setup in `Program.cs`:**
```csharp
builder.AddZeroTrustAuthentication();
// ...
app.UseZeroTrustMiddleware(); // After UseAuthentication/UseAuthorization
```

### Identity Provider (Keycloak)

Keycloak serves as the external identity provider via OpenID Connect:

| Setting | Source | Description |
|---|---|---|
| `Keycloak:AuthServerUrl` | Aspire | Keycloak server URL |
| `Keycloak:Realm` | Aspire | Keycloak realm name |
| `Auth:Audience` | Config | JWT audience claim |
| `Auth:ApiScope` | Config | Required API scope |
| `Auth:ClientId` | Config | OAuth client ID |
| `Auth:ClientSecret` | Config | OAuth client secret |

### JWT Validation Rules

```
Issuer:          Validated — must match Keycloak realm URL
Audience:        Validated — must match configured audience
Lifetime:        Validated — token must not be expired
Clock skew:      30 seconds maximum (tight for security)
HTTPS metadata:  Required in production, relaxed in development
MapInboundClaims: Disabled — preserves Keycloak's original claim names
```

Claim mapping:
- `NameClaimType` → `preferred_username`
- `RoleClaimType` → `roles`

### Token Introspection (Kill Switch)

Optional token introspection enables instant token revocation without waiting for JWT expiry:

```
Auth:IntrospectionEnabled   = true      # Enable introspection
Auth:IntrospectionCacheSeconds = 60     # Cache introspection results
```

The `TokenIntrospectionMiddleware` calls Keycloak's introspection endpoint to verify tokens are still active. Results are cached to amortize latency.

### BFF Token Proxy

`KeycloakTokenProxy` implements the Backend-for-Frontend pattern. All token lifecycle management (login, refresh, logout) is delegated to the server — the frontend never handles tokens directly. Resource Owner Password Credentials (ROPC) is rejected.

Authentication endpoints:
- `POST /api/v1/auth/token`: exchange the code from Keycloak for tokens
- `POST /api/v1/auth/refresh`: new tokens
- `POST /api/v1/auth/revoke`, `POST /api/v1/auth/logout`: end the session
- `GET /api/v1/auth/session`: who is signed in, and with which roles

People register and type their password only at Keycloak.

All auth endpoints are rate-limited with the `AuthStrict` policy (20 requests/minute per visitor address) for the code exchange, and `AuthSession` (60 requests/minute) for refresh, revoke and logout.

## Authorization

### Role-Based Access Control (RBAC)

Five authorization policies are configured:

| Policy | Requirement | Usage |
|---|---|---|
| `AdminOnly` | `admin` role | Orders, changing and deleting categories, the low-stock list, manual reservations, deleting photos |
| `VendorOnly` | `admin` or `vendor` role | Products, new categories, stock, photo upload. A vendor can change only their own products and their stock; for others the answer is `404` |
| `CustomerOnly` | `customer` role | Customer-specific operations |
| `OwnerOnly` | Resource owner match | Users can only access their own resources |
| `AdminElevated` | `admin` role + `X-Admin-Api-Key` header + recent sign-in | Dangerous admin operations (DLQ, finance, order recovery, erasing a customer's data) |

### Claims Transformation

`OidcRoleClaimsTransformation` flattens nested Keycloak role claims (from `realm_access.roles` and `resource_access.{client}.roles`) into flat .NET `roles` claims, enabling standard `policy.RequireRole()` checks.

### Second factor for administrators

A password is not enough for the `admin` role. `OidcRoleClaimsTransformation` grants it only when the
token's `amr` claim contains `otp`; otherwise the role is left out and `/auth/session` reports
`second_factor_missing`, so the storefront can send the person to sign in again. The Keycloak flow that asks for
the code is in `tools/keycloak/parts/admin-second-factor.json`. `Auth__AdminSecondFactor__Required` is on in
every environment except Development and Testing, and cannot be turned off in Production or Staging.

### Admin Elevated Authorization

The `AdminElevated` policy implements defense-in-depth for critical operations:

1. **Role check** — must have `admin` role
2. **API key** — a valid `X-Admin-Api-Key` header, compared in constant time
3. **Recent sign-in** — the `auth_time` of the token is at most `MaxAuthAgeMinutes` old

```json
{
  "Auth": {
    "AdminElevated": {
      "ApiKey": "at least 32 characters",
      "MaxAuthAgeMinutes": 15,
      "SecurityMode": "Strict"
    }
  }
}
```

### Resource Owner Authorization

`ResourceOwnerAuthorizationHandler` ensures users can only access their own resources. The handler extracts the `sub` claim and compares it against the route parameter (default: `userId`).

```csharp
// Endpoint registration
group.MapGet("/{userId}/orders", ...)
    .RequireAuthorization("OwnerOnly");
```

## Personal data

- The shop never sees a card number: Stripe's form sends it straight to Stripe.
- Names, addresses, phones and emails are erased from closed orders after `Ordering:Retention:Years` full calendar years
  (3 by default), and on request with `POST /api/admin/customers/{id}/erase-personal-data`.
- Passwords are only in Keycloak.
- The database does not encrypt single columns. Protect the server's disk and the backups, see [The shop on one server](SERVER.md).

## Rate Limiting

### Policies

| Policy | Type | Limit | Window | Usage |
|---|---|---|---|---|
| **Global** | Fixed Window | 100 req/min per user, or per IP before sign-in | 1 min | All endpoints |
| **Global**, own servers | Fixed Window | 3000 req/min per server | 1 min | Anonymous calls from a private address: the storefront's cached catalog reads, health probes |
| `AuthStrict` | Fixed Window | 20 req/min per IP | 1 min | Code exchange at sign-in |
| `AuthSession` | Fixed Window | 60 req/min per IP | 1 min | Refresh, revoke, logout |
| `Webhook` | Fixed Window | 1000 req/min (pooled) | 1 min | Stripe webhooks |
| `PerUser` | Token Bucket | 60 burst, 10/10s refill | — | Basket, orders |
| `AdminStrict` | Fixed Window | 10 req/min per admin | 1 min | DLQ, finance, recovery |

### Whose limit it is

The limiter runs after authentication, so a signed-in user is counted by user id. Before sign-in it counts by IP address. The storefront calls the API from one server, so it passes the visitor's address in `X-Forwarded-For`. The API believes that header only from `ForwardedHeaders__KnownNetworks`.

- The reverse proxy must add the visitor's address to `X-Forwarded-For`. Without it, visitors are counted together.
- `TRUSTED_PROXY_HOPS` (storefront, default 1) is the number of proxies in front of it. Set it to 2 when a CDN stands before the reverse proxy.

### Rate Limit Response

`429 Too Many Requests` with problem details, and a `Retry-After` header that says how many seconds to wait.

## Transport Security

### Kestrel Hardening

`AddEnterpriseWebHost()` configures:

| Setting | Value | Purpose |
|---|---|---|
| `AddServerHeader` | `false` | Hide server version |
| `AllowResponseHeaderCompression` | `true` | Performance |
| HTTP protocols | HTTP/1.1 + HTTP/2 | The proxy in front handles TLS | |
| `MaxRequestBodySize` | 50 MB, 1 MB for webhooks | DoS prevention |
| `RequestHeadersTimeout` | 30 seconds | Slowloris protection |

### HSTS

HTTP Strict Transport Security is enabled in non-development environments via `UseEnterpriseWebHost()`.

### Security headers

Every answer of the API, errors included, carries the OWASP headers for APIs
([`SecurityHeadersExtensions.cs`](../src/Kernel.Adapters/NetCommerce.Kernel.AspNetCore/SecurityHeadersExtensions.cs)). The
storefront sets its own Content Security Policy in `next.config.ts`.

### CORS

Only the addresses in `Cors:AllowedOrigins` may call the API from a browser. Outside Development and Testing the API does
not start with an empty list.

## Build Hardening

### Compiler Security

From `Directory.Build.props`:

| Setting | Value | Purpose |
|---|---|---|
| `TreatWarningsAsErrors` | `true` (Release/CI) | No silent issues |
| `ControlFlowGuard` | `true` | Control-flow integrity |
| `Deterministic` | `true` | Reproducible builds |
| `NuGetAudit` | `true` | Vulnerability scanning |
| `NuGetAuditLevel` | `moderate`, transitive packages included | A known vulnerability stops the build |

### Checks in CI

| Check | When | Stops |
|---|---|---|
| CodeQL (C#, TypeScript, workflows) | Pull requests, `main`, weekly | Reports to GitHub's Security tab |
| NuGet audit, locked restore | Every build | The build |
| Trivy scan of the API image | Image build and release | Known HIGH or CRITICAL vulnerabilities that have a fix |
| SBOM and provenance | Release | Attached to the image |
| Actions pinned to a commit, read-only token by default | Always | |
| Dependabot | Weekly | Opens grouped updates |

The container image has no shell and no package manager, and runs without root rights (UID 1654).

## Webhook Security

### Stripe Signature Verification

All incoming Stripe webhooks are verified using HMAC-SHA256 signatures:

```csharp
var stripeEvent = EventUtility.ConstructEvent(
    json,
    request.Headers["Stripe-Signature"],
    webhookSecret
);
```

Invalid signatures return `400 Bad Request` immediately. A body over 1 MB is refused before it is read.

### Webhook Idempotency

Processed webhook events are tracked in the `ProcessedWebhookEvent` entity. Duplicate deliveries are detected via `INSERT ... ON CONFLICT DO NOTHING` and return `200 OK` without reprocessing.

## Request Idempotency

Order creation requires an `X-Idempotency-Key` header (must be a valid GUID). The `IdempotencyFilter` validates the header and injects it into the `CreateOrderCommand`. Duplicate order submissions with the same key are deduplicated.

```http
POST /api/v1/orders
X-Idempotency-Key: 550e8400-e29b-41d4-a716-446655440000
```

## Antiforgery

Antiforgery protection is enabled via `builder.Services.AddAntiforgery()` and `app.UseAntiforgery()` for form-based submissions.

## Tenant Isolation

Orders belong to a tenant. The tenant comes only from the signed token, never from a header, and an EF Core filter on every
query keeps the tenants apart. The filter works in the application: someone with direct SQL access sees all rows.

## Security Checklist

| Control | Status |
|---|---|
| JWT validation (issuer, audience, lifetime) | Implemented |
| Token introspection (instant revocation) | Optional, configurable |
| Role-based access control (5 policies) | Implemented |
| Resource owner authorization | Implemented |
| Admin elevated authorization (role + key + recent sign-in) | Implemented |
| One-time code for administrators | Implemented, mandatory in Production |
| Erasure of old personal data | Implemented |
| Rate limiting (5 policies) | Implemented |
| Server header suppressed | Implemented |
| HSTS in production | Implemented |
| CORS with allowlist | Implemented |
| Request body size limits | 50 MB, webhooks 1 MB |
| Header timeout protection | 30 seconds |
| Antiforgery protection | Enabled |
| Webhook signature verification | Implemented |
| Webhook idempotency | Implemented |
| Request idempotency (orders) | Implemented |
| ControlFlowGuard | Enabled |
| NuGet vulnerability auditing | Enabled |
| TreatWarningsAsErrors (CI) | Enabled |
| Tenant data isolation | Implemented |
| Code, image and dependency scanning | Implemented |

## Related Documentation

- [Architecture](ARCHITECTURE.md) — system design and middleware pipeline
- [API Reference](API_REFERENCE.md) — endpoint auth requirements
- [Webhook Reference](WEBHOOK_REFERENCE.md) — Stripe webhook security
- [Deployment](DEPLOYMENT.md) — production security configuration
- [Operations](OPERATIONS.md) — security monitoring
