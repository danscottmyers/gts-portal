# GTS Portal — Design Document

**Status:** Approved (design phase complete, pending implementation)
**Date:** 2026-11-13
**Iteration:** 1 — Portal shell + Weather sub-app

---

## 1 · Understanding Summary

- **What**: A responsive web portal (React SPA + .NET 8 API) that hosts multiple
  sub-applications. Each sub-app enforces its own Viewer / Contributor / Admin
  permission set. Iteration one delivers the portal shell plus one sub-app:
  **Today's Weather Report** (National Weather Service data).
- **Why**: Establish a reusable foundation for future internal tools — auth,
  roles, navigation, design-system styling — without rebuilding them per sub-app.
- **Who**: Ashley internal employees (~hundreds of users), on desktop and mobile
  browsers.
- **Key constraints**: Ashley Design System UI; real Keycloak OIDC from day one;
  app-managed role assignments in the portal's own Postgres DB; mobile-first
  responsive standards (44px touch targets, fluid type); P6M-shaped config and
  secrets so promotion is a config exercise later.
- **Explicit non-goals (iteration one)**: deploying to a P6M cluster, additional
  sub-apps, offline/PWA installability, weather data editing or user-submitted
  content.

## 2 · Assumptions

1. Weather is read-only; Viewer is the only role that matters for consuming it.
   Contributor/Admin exist in the model and take effect on future sub-apps and
   on the role-assignment admin screen (Admin only).
2. Role hierarchy per sub-app: **Admin ⊃ Contributor ⊃ Viewer** (higher roles
   imply lower-role capabilities).
3. Local dev database is Postgres in Docker (CNPG-shaped config), not SQLite.
4. Keycloak realm URL and client ID are supplied by the identity team and kept
   in config — never hardcoded.
5. The portal home page lists only the sub-apps the signed-in user can access.
6. Bootstrap admins come from config (`Portal:SeedAdmins`, Keycloak user IDs).
7. Weather grants Viewer to every authenticated user via the sub-app registry's
   `default_role` mechanism.

## 3 · Dependencies / Open Items

| Item | Owner | Needed by |
|---|---|---|
| Keycloak dev realm URL + client ID (OIDC, PKCE) | Identity team / requestor | Auth integration testing |
| Seed admin Keycloak user IDs | Requestor | First login bootstrap |
| Confirmation that `@ashley/auth-react` and `Ashley.Authentication` packages are available in the internal feed | Dev team | Implementation start |

## 4 · Decision Log

| # | Decision | Choice | Alternatives considered | Rationale |
|---|---|---|---|---|
| 1 | Stack | React SPA + .NET 8 API | Node API, Vue, HTML prototype | Documented Ashley auth integration patterns exist for exactly this pairing |
| 2 | Authentication | Real Keycloak OIDC (PKCE) from day one | Stub auth with seam | Ashley standard mandates Keycloak; custom auth forbidden without approval |
| 3 | Per-sub-app roles | App-managed in portal DB + in-portal admin screen | Keycloak-managed roles, hybrid | Flexible, no IT ticket per grant; admin screen is itself a sub-app |
| 4 | Weather source | National Weather Service (`api.weather.gov`) | Open-Meteo, OpenWeatherMap | Free, official, no API key, US coverage fits Ashley |
| 5 | Location | Browser geolocation + ZIP/address search fallback | Fixed Ashley location list, manual only | Best mobile UX; graceful degradation |
| 6 | Geocoding | US Census Geocoder (backend-proxied) | Vendor geocoders | Free, keyless, US-only — consistent with NWS |
| 7 | Architecture | Modular monolith + sub-app registry | Microfrontends, Razor islands | Multi-sub-app growth without operational weight; matches Ashley standards' assumptions |
| 8 | Deployment | Local now, P6M-ready structure | Deploy to P6M now, no platform shape | Fast iteration; promotion stays a config exercise |
| 9 | Audience/scale | Internal tool (~hundreds) | Company-wide rollout | Modest traffic; caching sufficient; no autoscaling in iteration one |
| 10 | Repo location | `OneDrive - Ashley Furniture Industries, Inc\Master\Development\GTS Portal` | source/repos, dev | User-selected; OneDrive sync caveat noted |

## 5 · Architecture & Repository Layout

```
GTS Portal/
├── frontend/                 # React 18 + TypeScript (Vite)
│   └── src/
│       ├── app/              # Portal shell: layout, router, AuthProvider
│       ├── features/         # one folder per sub-app
│       │   ├── weather/
│       │   └── role-admin/
│       ├── lib/              # API client, permission hooks, guards
│       └── styles/           # Ashley design-system CSS (ads-* classes)
├── backend/                  # .NET 8
│   └── src/
│       ├── Portal.Api/       # Host: auth, middleware, response envelope
│       ├── Portal.Core/      # Shared: identity, permissions, registry
│       └── Portal.Modules.Weather/   # Weather module: endpoints + NWS client
├── db/                       # SQL migrations (EF Core)
├── tests/                    # unit / integration / e2e / accessibility
├── docker-compose.yml        # Local: Postgres + dev Keycloak
└── docs/                     # This document, decision log
```

**Sub-app plug-in mechanism:**

- **Backend**: each module is a class library exposing `Add{X}Module()` that
  registers its endpoints/services under `/api/v1/{key}/…`. The host knows
  nothing about module internals.
- **Frontend**: each feature folder exports route + nav metadata (name, icon,
  route, required permission). The shell renders nav from a registry array.
- **Database**: `sub_applications` table is the source of truth; served at
  `GET /api/v1/subapps`; the Home page renders from it.

## 6 · Authentication & Permissions

**Auth flow**: SPA authenticates via `@ashley/auth-react` (`AuthProvider`,
`useAuth`); fallback to `oidc-client-ts` behind identical hook names if the
package is unavailable. Access token sent as `Authorization: Bearer`; API
validates the Keycloak JWT (issuer, audience, signature). No passwords in code.

**Data model:**

```
sub_applications      id, key ('weather'), name, icon, route,
                      default_role (nullable), enabled
user_sub_app_roles    id, user_sub (Keycloak 'sub' claim),
                      sub_app_id, role ('viewer'|'contributor'|'admin'),
                      UNIQUE (user_sub, sub_app_id)
audit_log             id, actor_sub, action, target, timestamp
```

**Effective role** = highest explicit row, else `default_role` when the sub-app
defines one. Weather ships with `default_role = viewer`.

**Enforcement**: backend is the source of truth. Endpoints carry
`[RequireSubAppRole("weather", "viewer")]` — an ASP.NET authorization handler
resolving effective role from the DB (per-request cached). SPA `PermissionGuard`
mirrors for UX only (nav hiding, route blocking) and is never the boundary.
Admin-only role endpoints write `audit_log`.

**Bootstrap admins**: `Portal:SeedAdmins` (config) lists Keycloak user IDs;
listed users receive a global portal-admin grant at startup, letting them manage
roles on every sub-app via the Role Admin screen.

## 7 · Weather Sub-App

**Data flow** (all upstream calls happen in the backend):

1. Frontend obtains coordinates — `navigator.geolocation` on explicit user
   action; fallback ZIP/address search.
2. Search resolves via US Census Geocoder (backend-proxied, debounced).
3. `GET /api/v1/weather/today?lat=&lon=` → backend calls NWS
   `points/{lat},{lon}` (4-decimal precision), fetches the gridpoint hourly
   forecast + `alerts/active?point=`.
4. Response shape:

```
TodayWeatherReport {
  locationLabel, observedAt (ISO 8601 UTC),
  current:  { tempF, condition, icon },
  today:    { highF, lowF, precipChancePct, shortForecast, detailedForecast },
  hourly:   [ { time, tempF, precipChancePct, condition } ],   // rest of today
  alerts:   [ { severity, title, description } ]
}
```

**"Today" definition**: the location's local calendar day, derived from the UTC
offset embedded in NWS forecast periods (no extra timezone API; DST-safe).

**Resilience**:

- NWS requires an identifying `User-Agent` — config `Weather:NwsUserAgent`.
- Point→gridpoint cached 24h; forecasts cached 10 min (in-memory now, ValkeyCache
  drop-in on P6M).
- NWS unreachable → serve last-good cache marked "as of …"; no cache → 502 with
  the standard safe message.
- Non-US coordinates (NWS 404) → 422 `DOMAIN_UNSUPPORTED_LOCATION`, friendly
  message, search fallback offered.
- Rate limiting: leaky-bucket defaults (100 req/min/user) at the gateway;
  caching keeps NWS usage gentle.

**Endpoints** (API standard: `/v1/` path versioning, `data`/`meta` envelope,
`error` shape, ISO 8601 UTC timestamps):

- `GET /api/v1/weather/today?lat={lat}&lon={lon}` — requires weather-viewer
- `GET /api/v1/weather/search?q={query}` — requires weather-viewer
- `GET /api/v1/subapps` — authenticated; includes caller's effective role
- `GET/PUT/DELETE /api/v1/subapps/{key}/roles` — portal admin (or sub-app admin)

## 8 · Portal Shell & Screens

**Shell**: app bar with portal name; hamburger (mobile) / horizontal nav
(desktop); compact `ads-user-profile` + `ads-role-badge`; sign-out via Keycloak
logout endpoint.

**Home ("My Apps")**: card grid from `/api/v1/subapps` filtered to accessible
sub-apps. 1 column phones / 2 tablets / auto-fit desktop.

**Weather screen**:

- Explicit "Use my location" primary button (`ads-btn ads-btn--primary`, 44px)
  — geolocation never fires on page load.
- Declined/unavailable → `ads-combobox` search with debounced backend lookups.
- Report layout: current-conditions hero; high/low/precip row; horizontally
  scrollable hourly strip (grid on desktop); NWS alerts as dismissible warning
  banners; "as of" timestamp on each block.
- States: skeleton loaders; `ads-toast ads-toast--error` with Retry.

**Role Admin (Admin-only)**: pick sub-app → assigned users with role badges →
grant/revoke by email or user ID. Wrapped in `PermissionGuard`; API re-checks.

**Styling**: `ads-*` classes only — BEM naming, design tokens, fluid `clamp()`
typography, 16px mobile inputs (iOS zoom prevention). No bespoke CSS beyond
layout glue.

## 9 · Error Handling

- Global exception middleware: full details logged internally with correlation
  `requestId`; response carries only the safe customer message per the Ashley
  error-handling standard (500 → "Something went wrong on our end…").
- Error codes: `AUTH_PERMISSION_DENIED` (403), `API_INVALID_REQUEST` (400),
  `VALIDATION_ERROR` (400), `DOMAIN_UNSUPPORTED_LOCATION` (422), upstream
  failures as 502/504.
- Upstream resilience: one retry then circuit breaker; stale-cache fallback with
  "as of" marker.
- Lat/lon bounds-checked (−90…90, −180…180) before upstream calls.
- Severity-based logging; alerting only for critical classes (e.g. DB loss).
- All role changes audited regardless of outcome.
- Frontend: `ads-error-boundary` around each sub-app slot (one sub-app crash
  never takes down the shell); failed calls → `ads-toast ads-toast--error` +
  Retry; explicit offline detection.

**Edge cases**: US-only enforcement with graceful fallback; late-night "today"
labels next periods with tomorrow's date instead of an empty section; NWS alert
dedup by event key and expiry filtering; "today" always computed server-side
from location offset — device clock never trusted.

## 10 · Testing Strategy

Per Ashley testing standards v2.0.0: tests under `/tests`
(unit / integration / e2e / accessibility); coverage floors 80%
statements/lines/functions, 75% branches; 95% targets on critical code
(permission resolution, auth policies).

- **Backend (xUnit + Moq)**: effective-role resolution; NWS→report mapping
  against recorded fixtures; "today" window incl. DST boundaries.
  Integration via `WebApplicationFactory` + Testcontainers Postgres: registry
  endpoint, role grant/revoke + audit, every endpoint's 403 path.
  NWS/Census always mocked (`HttpMessageHandler` fixtures) — never live.
- **Frontend (Vitest + Testing Library)**: report rendering from fixtures;
  loading/error states; `PermissionGuard` states; combobox debounce + keyboard;
  geolocation grant/deny/unavailable.
- **E2E (Playwright)**: login → Home → Weather (mocked geolocation) → report;
  search fallback; admin role grant visible. Chromium/Firefox/WebKit, mobile +
  desktop viewports.
- **Accessibility & design system**: `axe-core` on every screen; keyboard nav;
  stylelint enforcing BEM `ads-*` and token-only styling.
- **CI**: tests + coverage + accessibility on every PR; block merge on failure.

## 11 · Configuration (P6M-ready)

Config values read from configuration providers only — user-secrets locally,
Key Vault on P6M:

| Key | Purpose |
|---|---|
| `Authentication:Keycloak:Authority` | Realm issuer URL |
| `Authentication:Keycloak:ClientId` | OIDC client ID |
| `Authentication:Keycloak:Audience` | Token audience for API validation |
| `Portal:SeedAdmins` | Semicolon-separated Keycloak user IDs |
| `Weather:NwsUserAgent` | Contact string required by NWS API policy |
| `ConnectionStrings:Portal` | Postgres connection string |

---

## Appendix · Standards Consulted

The following Ashley standards tools were consulted via the `ashley-standards`
MCP server during design: `get_application_templates`,
`get_authentication_standards` (v2.0.0), `get_mobile_responsive_standards`
(v1.0.0), `get_api_standards` (v2.0.0), `get_error_handling_standards` (v1.0.0),
`get_testing_standards` (v2.0.0), `get_component_catalog`, `get_css_class_reference`,
`get_naming_conventions`. The responses carried no standard id or source URL in
the citation envelope (EAT-1581), so no formal citations are recorded — versions
above are as self-reported in the documents.
