# GTS Portal — Weather Iteration Implementation Plan

> **For Claude:** REQUIRED SUB-SKILL: Use `executing-plans` to implement this plan task-by-task.

**Goal:** Build the GTS Portal foundation (Keycloak auth + per-sub-app RBAC) and its first sub-app — Today's Weather Report from the National Weather Service — running locally on desktop and mobile.

**Architecture:** Modular monolith per the approved design (`docs/design.md`): React 18 SPA + .NET 8 minimal API, Postgres, sub-app registry drives nav/routes/permissions. Backend is the security boundary; SPA guards are UX only.

**Tech Stack:** React 18 + TypeScript + Vite, react-router, `react-oidc-context` (wrapped in Ashley hook names), .NET 8 minimal APIs, EF Core 8 + Npgsql, xUnit + Moq, Testcontainers, Vitest + Testing Library, Playwright, `ads-*` design-system CSS, Docker (Postgres 16 + Keycloak 26).

**Reference:** `docs/design.md` is the source of truth for every decision below. Do not re-litigate decisions; log deviations in `docs/decision-log-addendum.md`.

---

## Task 1: Prerequisites gate

**Steps:**

1. Run and record results (all paths quoted — repo path contains spaces):
   ```powershell
   dotnet --version        # expect 8.0.428
   node --version          # expect v24.x
   git --version           # expect 2.54+
   docker --version        # expect 4.99+ engine (USER CONFIRMS WHEN INSTALLED)
   ```
2. Initialize the repository (from the repo root):
   ```powershell
   git init
   git add docs/
   git commit -m "docs: gts portal design and implementation plan"
   ```
3. **GATE:** Tasks 2, 7 (integration tests), 14 (E2E) require Docker running. Tasks 3–6, 8–13, 15 (non-integration) do not — if Docker is not yet ready, proceed with those in order and return.
4. Configure git identity if unset: `git config --global user.name` / `user.email` — verify non-empty.

## Task 2: Local infrastructure (Docker-gated)

**Files:**
- Create: `docker-compose.yml`
- Create: `keycloak/import/gts-portal-dev-realm.json`
- Create: `.env` (dev-only values; gitignored)

**Step 1: `docker-compose.yml`**

```yaml
services:
  db:
    image: postgres:16-alpine
    environment:
      POSTGRES_USER: portal
      POSTGRES_PASSWORD: portal-dev
      POSTGRES_DB: gts_portal
    ports: ["5432:5432"]
    volumes: [portal-db:/var/lib/postgresql/data]
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U portal -d gts_portal"]
      interval: 5s
      timeout: 3s
      retries: 10
  keycloak:
    image: quay.io/keycloak/keycloak:26.0
    command: start-dev --import-realm
    environment:
      KC_BOOTSTRAP_ADMIN_USERNAME: admin
      KC_BOOTSTRAP_ADMIN_PASSWORD: admin-dev
      KC_HTTP_PORT: 8080
    volumes:
      - ./keycloak/import:/opt/keycloak/data/import
    ports: ["8080:8080"]
    depends_on: []   # Keycloak does not need the app DB in dev
volumes:
  portal-db:
```

**Step 2: Realm import** `keycloak/import/gts-portal-dev-realm.json` — realm `gts-portal-dev` with:
- Client `gts-portal`: `publicClient: true`, standard flow, PKCE S256 (`attributes: { "pkce.code.challenge.method": "S256" }`), `redirectUris: ["http://localhost:5173/*"]`, `webOrigins: ["http://localhost:5173"]`, audience mapper adding `gts-portal` to `aud` (`protocolMapper: "oidc-audience-mapper"`, `included.client.audience: "gts-portal"`), default scopes `profile,email`.
- User `dev-admin` (enabled, email `dev-admin@ashley.dev`, non-temporary password `dev-password`, givenName Dev, lastName Admin).

**Step 3: Run and verify**

```powershell
docker compose up -d
Start-Sleep 30
(Invoke-WebRequest -Uri "http://localhost:8080/realms/gts-portal-dev/.well-known/openid-configuration" -UseBasicParsing).StatusCode   # expect 200
docker compose ps   # both services healthy/running
```

**Step 4: Commit**
```powershell
git add docker-compose.yml keycloak/ .gitignore
git commit -m "chore: local dev infrastructure (Postgres, Keycloak dev realm)"
```

## Task 3: Backend solution scaffold

**Files:** Create `backend/GTS.Portal.sln`, projects `Portal.Api`, `Portal.Core`, `Portal.Modules.Weather`, test projects `Portal.Api.Tests`, `Portal.Core.Tests`, `Portal.Modules.Weather.Tests`.

**Steps:**

1. Scaffold (from `backend/`):
   ```powershell
   dotnet new sln -n GTS.Portal
   dotnet new web   -n Portal.Api -o src/Portal.Api
   dotnet new classlib -n Portal.Core -o src/Portal.Core
   dotnet new classlib -n Portal.Modules.Weather -o src/Portal.Modules.Weather
   dotnet new xunit -n Portal.Core.Tests -o tests/Portal.Core.Tests
   dotnet new xunit -n Portal.Api.Tests -o tests/Portal.Api.Tests
   dotnet new xunit -n Portal.Modules.Weather.Tests -o tests/Portal.Modules.Weather.Tests
   dotnet sln add (Get-ChildItem -Recurse *.csproj).FullName
   ```
2. References: Api → Core + Weather; Weather → Core; test projects → their subject (+ Api.Tests → Core).
3. Packages: Api `Microsoft.AspNetCore.Authentication.JwtBearer`, `Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.EntityFrameworkCore.Design`; all classlibs `Microsoft.EntityFrameworkCore` where needed; Weather `Microsoft.Extensions.Http.Polly`; Api.Tests `Microsoft.AspNetCore.Mvc.Testing`, `Testcontainers.PostgreSql`, `Microsoft.EntityFrameworkCore` design-time; all test projects `Moq`, `FluentAssertions`.
4. `src/Portal.Api/Properties/launchSettings.json`: API on `http://localhost:5000`.
5. `dotnet build` — expect `Build succeeded. 0 Error(s)`.
6. Commit: `git commit -m "chore: backend solution scaffold"`.

## Task 4: Domain model + effective-role resolution (TDD)

**Files:**
- Create: `src/Portal.Core/Domain/SubApplication.cs`, `UserSubAppRole.cs`, `AuditLogEntry.cs`, `SubAppRole.cs`
- Create: `src/Portal.Core/Data/PortalDbContext.cs`, `src/Portal.Core/Permissions/IRoleResolver.cs`, `RoleResolver.cs`
- Create: `src/Portal.Core/SeedData/SubAppRegistry.cs`
- Test: `tests/Portal.Core.Tests/Permissions/RoleResolverTests.cs`
- Create: `db/migrations/` (via `dotnet ef migrations add Initial`)

**Step 1: Failing tests** — `RoleResolverTests.cs` (AAA pattern, FluentAssertions):

```csharp
public class RoleResolverTests
{
    private static SubApplication Weather(string? defaultRole = SubAppRole.Viewer) =>
        new() { Id = 1, Key = "weather", Name = "Weather", Route = "/weather",
                DefaultRole = defaultRole, Enabled = true };

    [Fact] public void Highest_explicit_role_wins_over_default() { /* admin row + default viewer => Admin */ }
    [Fact] public void Default_role_applies_when_no_row()        { /* no rows + default viewer => Viewer */ }
    [Fact] public void No_row_and_no_default_means_no_access()   { /* null default => None */ }
    [Fact] public void Disabled_sub_app_means_no_access()        { /* Enabled=false => None regardless */ }
    [Fact] public void Admin_implies_contributor_implies_viewer(){ /* CanView/CanContribute/CanAdminister checks */ }
}
```

**Step 2:** `dotnet test tests/Portal.Core.Tests` — expect FAIL (`RoleResolver` not found).

**Step 3: Implement** — `SubAppRole` enum `Viewer=1, Contributor=2, Admin=3`; `RoleResolver.ResolveAsync(userSub, subAppKey)` returns `SubAppRole?` using: disabled → null; explicit row → max by enum; else `DefaultRole`. EF entities with `UNIQUE (user_sub, sub_app_id)` index; `AuditLogEntry(actor_sub, action, target, detail, occurred_at)`. Registry seed: one row, weather, `DefaultRole = Viewer`.

**Step 4:** `dotnet test tests/Portal.Core.Tests` — expect PASS (all 5).

**Step 5:** `dotnet ef migrations add Initial --project src/Portal.Core --startup-project src/Portal.Api` (design-time factory reading `ConnectionStrings:Portal`); commit `feat: domain model and role resolution`.

## Task 5: Response envelope + global error middleware (TDD)

**Files:**
- Create: `src/Portal.Api/Middleware/Envelope.cs`, `GlobalErrorMiddleware.cs`
- Test: `tests/Portal.Api.Tests/EnvelopeTests.cs` (unit-level serializer checks)

**Contract (Ashley API standard):** success `{ "data": …, "meta": { "timestamp": ISO-8601-UTC, "version": "v1", "requestId": … } }`; error `{ "error": { "code", "message", "details" }, "meta": { … } }`. Helpers: `Results.Extensions.OkEnvelope(data)`, `FailEnvelope(status, code, message, details?)`. `GlobalErrorMiddleware`: catches unhandled exceptions, logs full detail at `Error` with `requestId`, returns 500 envelope with safe message "Something went wrong on our end. We're working to fix it." — never exception text.

**Steps:** failing test asserting envelope shape, UTC `Z` timestamp, safe message on 500, `requestId` present → implement → pass → commit `feat: api envelope and safe global error handling`.

## Task 6: Keycloak auth + RequireSubAppRole policy (TDD)

**Files:**
- Create: `src/Portal.Api/Auth/RequireSubAppRoleAttribute.cs`, `SubAppRoleHandler.cs`, `SubAppRoleRequirement.cs`, `SeedAdminHostedService.cs`
- Modify: `src/Portal.Api/Program.cs`
- Test: `tests/Portal.Api.Tests/Auth/SubAppRoleHandlerTests.cs`

**Behavior:** JWT bearer (Authority `http://localhost:8080/realms/gts-portal-dev`, audience `gts-portal`, validate issuer/signature/lifetime). Policy resolves the caller's effective role via `IRoleResolver` (per-request memoized); requirement fails → 403 envelope `AUTH_PERMISSION_DENIED`. Global portal-admin: config `Portal:SeedAdmins` (Keycloak `sub` OR `preferred_username`, semicolon-separated) — matches get a synthetic role that passes any sub-app policy. **Config from providers only** (user-secrets locally); never hardcoded — the dev defaults live in `appsettings.Development.json` which is committed (no secrets in it).

**Tests** (mock `IRoleResolver`): admin passes viewer requirement; viewer passes viewer; None fails; seed-admin matches by username and sub. Also a `WebApplicationFactory` smoke test asserting an unauthenticated call to a protected endpoint returns 401 envelope (no Docker needed if factory swaps JWT validation for a test auth handler).

**Steps:** failing handler tests → implement → pass → commit `feat: keycloak auth and per-sub-app role policy`.

## Task 7: Registry + role-admin endpoints (Docker-gated for integration)

**Files:**
- Create: `src/Portal.Api/Endpoints/SubAppsEndpoints.cs`
- Test: `tests/Portal.Api.Tests/Integration/SubAppsEndpointsTests.cs`

**Endpoints:**
- `GET /api/v1/subapps` → list where user has effective role; each item `{ key, name, icon, route, myRole }`.
- `GET /api/v1/subapps/{key}/roles` (admin) → assignments.
- `PUT /api/v1/subapps/{key}/roles` (admin) `{ userSub, role }` → upsert; delete-by-null removes; writes `audit_log` (`role.granted` / `role.revoked`).
- `DELETE /api/v1/subapps/{key}/roles/{userSub}` (admin) → remove; audited.

**Tests:** `WebApplicationFactory` + Testcontainers Postgres (`[Trait("RequiresDocker","true")]`): seeding weather; viewer sees weather listed with `myRole=viewer` (default); admin grants/revokes and audit rows exist; non-admin PUT → 403. **Run:** `dotnet test tests/Portal.Api.Tests --filter "RequiresDocker!=true"` always; full suite when Docker is up.

**Steps:** failing integration tests → implement endpoints → pass → commit `feat: sub-app registry and role admin endpoints`.

## Task 8: Weather — today-window logic + NWS client (TDD, no Docker)

**Files:**
- Create: `src/Portal.Modules.Weather/TodayReport/TodayWindowSelector.cs`, `TodayWeatherReport.cs`, `Nws/NwsClient.cs`, `Nws/NwsModels.cs`, `IClock.cs`, `WeatherOptions.cs`
- Create: `tests/Portal.Modules.Weather.Tests/Fixtures/nws-points.json`, `nws-hourly.json`, `nws-alerts.json`
- Test: `tests/Portal.Modules.Weather.Tests/TodayWindowSelectorTests.cs`, `NwsClientMappingTests.cs`

**TodayWindowSelector rules (the tricky logic — full tests):**

```csharp
// periods: NWS hourly periods, each startTime carries the location's UTC offset
// now: IClock.UtcNow
// 1. offset = first period's offset
// 2. todayLocal = (now + offset).Date
// 3. todays = periods where startTime.LocalDateTime.Date == todayLocal
// 4. if todays empty → take tomorrow's periods, label isTomorrow=true
// 5. per-period offset used for ITS OWN date comparison (DST-boundary safe)
[Fact] Today_periods_returned_when_present()
[Fact] Late_night_labels_tomorrow_when_no_periods_remain_today()
[Fact] Period_offsets_differing_across_DST_boundary_are_handled()
```

**NwsClient:** `GetPointsAsync(lat, lon)` (4-decimal rounding) → forecast URLs; `GetHourlyAsync(url)`, `GetAlertsAsync(lat, lon)`; sends configured `Weather:NwsUserAgent` header; maps fixtures → `TodayWeatherReport` (temp °F, condition, icon, high/low, precip chance, hourly array, alerts deduped by event key, expired filtered). Polly: 1 retry, then circuit breaker.

**Tests:** selector logic (3 cases above + normal); mapping asserts against fixture JSONs; `HttpMessageHandler` mock — never live calls.

**Steps:** failing tests → implement → pass → commit `feat: weather today-window logic and NWS client`.

## Task 9: Weather + geocoder endpoints with caching

**Files:**
- Create: `src/Portal.Modules.Weather/CensusGeocoderClient.cs`, `WeatherEndpoints.cs`, `WeatherCache.cs`
- Test: `tests/Portal.Api.Tests/Integration/WeatherEndpointsTests.cs`

**Endpoints (envelope format, `/v1/`, weather-viewer policy, lat/lon bounds −90…90/−180…180 → 400 `VALIDATION_ERROR`):**
- `GET /api/v1/weather/today?lat=&lon=` — cached 10 min per gridpoint; point→grid cached 24h; upstream failure → serve stale (`stale: true` + `observedAt` surfaced); no cache → 502 envelope; NWS 404 (non-US) → 422 `DOMAIN_UNSUPPORTED_LOCATION`.
- `GET /api/v1/weather/search?q=` — Census Geocoder top-5 `{ label, lat, lon }`; upstream failure → 502.

**Tests:** happy path via mocked NWS/geocoder; bounds → 400; non-US → 422; upstream 500 → 502 envelope with safe message; cache-hit avoids second upstream call.

**Steps:** failing tests → implement → pass → commit `feat: weather and geocoder endpoints`.

## Task 10: Frontend scaffold + design-system CSS

**Files:**
- Create: `frontend/` (Vite react-ts), `frontend/src/app/…`, `frontend/src/styles/ads.css`

**Steps:**

1. `npm create vite@latest frontend -- --template react-ts`; add `react-router-dom react-oidc-context oidc-client-ts`; dev deps `vitest @testing-library/react @testing-library/user-event @testing-library/jest-dom jsdom`.
2. Feed check: `npm view @ashley/auth-react version` — if it resolves, adopt it; otherwise build our own `AuthProvider`/`useAuth`/`usePermissions`/`PermissionGuard` over `react-oidc-context` with **exactly the Ashley hook names** so a later package swap is mechanical. Document the outcome in `docs/decision-log-addendum.md`.
3. `styles/ads.css`: design tokens as CSS custom properties (colors, spacing, radii, fluid type via `clamp()` per mobile standard) and the BEM classes we use: `ads-btn` (+`--primary/--secondary/--ghost/--danger`, `--loading`, min-height 44px), `ads-heading--h1/h2/h3`, `ads-text--*`, `ads-card`, `ads-toast ads-toast--error`, `ads-role-badge`, `ads-user-profile`, `ads-combobox`, `ads-error-boundary`, `ads-auth-login`. Sourced from the component catalog specs.
4. Auth config from `import.meta.env` (`VITE_OIDC_AUTHORITY`, `VITE_OIDC_CLIENT_ID`), dev defaults matching the realm JSON; `.env.development` committed, no secrets.
5. Vite proxy `/api` → `http://localhost:5000`.
6. `npm run build` passes; commit `chore: frontend scaffold with ashley design-system base`.

## Task 11: Portal shell + Home (TDD)

**Files:**
- Create: `frontend/src/app/PortalShell.tsx`, `routes.tsx`, `AuthProvider.tsx`, `PermissionGuard.tsx`
- Create: `frontend/src/features/home/HomePage.tsx`
- Test: `frontend/src/app/__tests__/PortalShell.test.tsx`, `PermissionGuard.test.tsx`

**Behavior:** responsive shell (horizontal nav ≥768px, hamburger below per mobile standard), `ads-user-profile` chip + `ads-role-badge`, sign-out via Keycloak end-session. Home: fetch `/api/v1/subapps`, render `ads-card` grid (1/2/auto-fit columns) for accessible sub-apps; weather card links `/weather`. `PermissionGuard` states: loading → `ads-auth-guard--loading` skeleton; denied → "Access Restricted" overlay (`ads-auth-overlay`); ok → children.

**Tests:** shell renders nav from registry; guard hides vs blocks; home renders cards from mocked API; sign-out calls oidc logout. Commit `feat: portal shell, home grid, permission guard`.

## Task 12: Weather feature UI (TDD)

**Files:**
- Create: `frontend/src/features/weather/WeatherPage.tsx`, `useGeolocation.ts`, `LocationSearch.tsx`, `WeatherReport.tsx`, `api.ts`
- Test: `frontend/src/features/weather/__tests__/*.test.tsx`

**Behavior:** on mount, `idle` state with explanation + `ads-btn ads-btn--primary` "Use my location" (≥44px). Grant → `GET /weather/today`. Deny/unavailable → `ads-combobox` search (debounced 300ms, keyboard nav, no-results state) → pick → report. Report: hero (temp/condition/icon), high/low/precip row, horizontally scrollable hourly strip (grid ≥lg), alerts as dismissible warning banners, "as of" timestamps, `stale` badge when served from cache. Skeletons while loading; `ads-toast ads-toast--error` + Retry on failure; `ads-error-boundary` wraps the feature. Inputs 16px on mobile.

**Tests:** all states from mocked API fixtures (idle/grant/deny/report/error/stale); combobox debounce; alerts dismiss. Commit `feat: weather sub-app UI`.

## Task 13: Role-admin UI (TDD)

**Files:**
- Create: `frontend/src/features/role-admin/RoleAdminPage.tsx`, `UserPicker.tsx`
- Test: `frontend/src/features/role-admin/__tests__/RoleAdminPage.test.tsx`

**Behavior:** admin-only route (PermissionGuard + API re-check); sub-app list → assignments with `ads-role-badge` per user; grant by user ID/username + role picker; revoke with `ads-btn--danger` confirm; optimistic update rolled back on API error + toast. Commit `feat: role admin screen`.

## Task 14: E2E + accessibility (Docker-gated)

**Files:**
- Create: `frontend/e2e/portal.spec.ts`, `playwright.config.ts`, `.github/workflows/ci.yml` is Task 15

**Scenarios:** login via dev Keycloak → Home shows Weather card → open Weather with **mocked geolocation** → report renders; deny-geolocation → search fallback path; admin grants a role, viewer sees it. Viewports: iPhone 13, Pixel 6, 1280×800. `@axe-core/playwright` scan per page (zero critical violations). `stylelint` config enforcing `^ads-` class usage and no raw hex outside tokens.

**Steps:** install Playwright + browsers → write specs → run against compose stack → fix → commit `test: e2e and accessibility coverage`.

## Task 15: CI workflow

**Files:** Create `.github/workflows/ci.yml`

**Jobs:** `backend` (setup-dotnet 8.0.x; `dotnet build`; unit tests always; integration tests with a `postgres:16` service container; coverage gate ≥80/75/80/75 enforced via coverlet thresholds). `frontend` (`npm ci`; vitest --coverage; `npm run build`; stylelint). `e2e` — manual trigger or nightly (needs Keycloak/Postgres services + Playwright browsers). Lighthouse CI on PRs for Core Web Vitals (mobile ≥90). Block merge on failure per testing standard. Commit `ci: build, test, coverage, accessibility pipeline`.

## Task 16: README + final verification

**Files:** Create `README.md` (runbook: prerequisites, `docker compose up -d`, `dotnet ef database update`, `dotnet run --project src/Portal.Api`, `npm run dev`, config table from design §11, where to get realm URL/client ID), plus `docs/decision-log-addendum.md` entries accumulated during execution.

**Final verification:** full test suites green; manual desktop + mobile-viewport walkthrough; then call `ashley-standards` tools (validation + relevant standards) **before declaring the work complete** and emit the standards citation block per the managed profile rules.

---

## Execution notes

- Every task ends in a commit; never commit secrets (`.env` gitignored; dev-only values live in committed `appsettings.Development.json` / realm JSON are non-production).
- OneDrive caveat: if `node_modules`/`bin` sync churn causes file locks, pause sync during builds.
- Deviations from `docs/design.md` go in `docs/decision-log-addendum.md` immediately, never silently.
