# GTS Portal

An internal web portal that hosts small sub-applications behind one shared
shell — one login (Keycloak OIDC), one navigation, and per-sub-app role
checks (Viewer / Contributor / Admin) stored in the portal's own Postgres
database and managed in-app by an Admin-only Role Admin screen. Iteration
one ships the shell plus one sub-app: **Today's Weather Report**, backed by
the National Weather Service. The backend is .NET 8 (modular monolith), the
frontend is React + TypeScript (Vite).

- **Authoritative spec:** [`docs/design.md`](docs/design.md)
- **Deviations and locked-in choices:** [`docs/decision-log-addendum.md`](docs/decision-log-addendum.md)

> **Status — iteration one, written pre-Docker.** Every non-Docker command in
> this README was executed and passed on a machine **without Docker**.
> Steps that need Docker (Postgres, Keycloak, end-to-end tests) are marked
> **⏳ Docker-gated (pending)** — they are documented as they will be run once
> `docker-compose.yml` and the dev realm import land (plan Task 2). They do
> not work yet. Don't trust them until the marker is gone.

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 8.0.x | `global.json` pins `8.0.428` (`rollForward: latestFeature`) |
| Node.js | 24.x | matches CI (`node-version: 24`); npm 11 |
| Git | any recent | |
| Docker Desktop | — | **⏳ pending setup on this workstation.** Required only for the ⏳-marked steps: the Postgres + Keycloak containers, confirming integration against a real database, and E2E. Everything else in this runbook runs without it. |
| Ashley Artifactory npm access | — | the `ashley-npm` feed requires auth: your user-level `~/.npmrc` must point at `https://ashleyfurniture.jfrog.io/artifactory/api/npm/ashley-npm/` with a token. Every `resolved` URL in `frontend/package-lock.json` targets that feed — do **not** regenerate the lockfile against public npmjs.org (supply-chain policy). |

## Repository layout

```
GTS Portal/
├── backend/
│   ├── src/
│   │   ├── Portal.Api/                # Host: Keycloak auth, middleware, envelope, endpoints
│   │   ├── Portal.Core/               # Shared: DbContext, EF migrations, role resolution, registry seed data
│   │   └── Portal.Modules.Weather/    # Weather module: NWS client, today-window logic, geocoder client
│   ├── tests/
│   │   ├── Portal.Api.Tests/          # host + auth + endpoint integration (InMemory strategy)
│   │   ├── Portal.Core.Tests/
│   │   └── Portal.Modules.Weather.Tests/
│   ├── coverage.runsettings           # coverlet collector config (exclusions)
│   └── GTS.Portal.sln
├── frontend/
│   └── src/
│       ├── app/                       # shell: router, AuthProvider, PermissionGuard
│       ├── features/                  # home, weather, role-admin (+ shared registry.ts)
│       ├── lib/                       # API client, permissions, oidc
│       ├── styles/ads.css             # Ashley design-system classes (local implementation)
│       └── test/                      # vitest setup
├── docs/                              # design.md, decision-log-addendum.md, plans/
├── scripts/check-coverage.ps1         # backend coverage gate
└── .github/workflows/ci.yml
```

Design §5 also sketches `docker-compose.yml` and `keycloak/import/` — neither
exists yet (Docker-gated, plan Task 2). Tests live under `backend/tests/`
(not a repo-root `tests/`), which supersedes the design sketch.

## Quick start (local dev)

Run the commands from the repository root unless a step says otherwise.

### 1. Backend configuration

`backend/src/Portal.Api/appsettings.Development.json` ships dev defaults
(it is committed and contains no secrets). Required keys — design §11:

| Key | Purpose | Dev default |
|---|---|---|
| `Authentication:Keycloak:Authority` | Keycloak realm issuer URL | `http://localhost:8080/realms/gts-portal-dev` |
| `Authentication:Keycloak:Audience` | Audience the API validates in the JWT | `gts-portal` |
| `Authentication:Keycloak:ClientId` | OIDC client ID | `gts-portal` |
| `ConnectionStrings:Portal` | Postgres connection string | `Host=localhost;Port=5432;Database=gts_portal;Username=portal;Password=portal-dev` |
| `Portal:SeedAdmins` | Semicolon-separated Keycloak user IDs (or usernames) that bootstrap portal-admin | empty — nobody is an admin until you fill this in |
| `Weather:NwsUserAgent` | Identifying User-Agent required by NWS API policy; **validated at startup — the boot fails without it** | `GTS-Portal-Weather/0.1 (local development; contact@example.gov)` |

Optional tuning keys (defaults live in code, all currently optional):

| Key | Purpose | Default |
|---|---|---|
| `Weather:BaseUrl` | NWS base address (origin only) | `https://api.weather.gov` |
| `Weather:TimeoutSeconds` | Per-request NWS budget (seconds) | `10` |
| `Weather:ReportCacheSeconds` | Assembled-report cache TTL; `0` disables fresh caching (last-good still serves on failure) | `600` |
| `Weather:GeocoderBaseUrl` | US Census Geocoder base address | `https://geocoding.geo.census.gov` |
| `Weather:GeocoderTimeoutSeconds` | Geocoder per-request budget (seconds) | `5` |

The frontend reads its OIDC values from committed, non-secret env vars in
`frontend/.env.development`: `VITE_OIDC_AUTHORITY` and `VITE_OIDC_CLIENT_ID`
(same realm and client as the backend).

### 2. Database — ⏳ Docker-gated (pending)

Migrations exist but are **not** applied automatically at startup. Once the
Postgres container is running:

```powershell
cd backend
dotnet tool restore    # dotnet-ef 8.0.34 — the tool manifest lives in backend/.config, so this MUST run from backend/
dotnet ef database update --project src/Portal.Core --startup-project src/Portal.Api
```

`docker compose up -d` (once `docker-compose.yml` exists — plan Task 2) will
start Postgres 16 (`postgres:16-alpine`, db `gts_portal`, user `portal`) and
Keycloak 26 (`quay.io/keycloak/keycloak:26.0`) with the `gts-portal-dev`
realm imported from `keycloak/import/gts-portal-dev-realm.json`.

Until then this step fails with `Failed to connect to 127.0.0.1:5432` — that
is expected. Registry seeding (the `sub_applications` rows) runs at startup
independent of this and **tolerates a missing database**: it logs an error
and the host still boots.

### 3. Keycloak — ⏳ Docker-gated (pending)

Run the compose stack as above; the dev realm will provide the OIDC endpoints
at `http://localhost:8080/realms/gts-portal-dev` with client `gts-portal`
(PKCE) and a seeded dev user `dev-admin` / `dev-password` for first login.
Until Keycloak is up, protected endpoints answer with the standard
401 envelope — by design, not a bug:

```json
{"error":{"code":"AUTH_UNAUTHENTICATED","message":"Please check your login credentials and try again."},"meta":{"timestamp":"2026-11-17T17:44:36.376Z","version":"v1","requestId":"…"}}
```

### 4. Run the backend

```powershell
dotnet run --project backend/src/Portal.Api
```

→ http://localhost:5000 (the `http` launch profile, Development environment).
Without Postgres/Keycloak you will see a registry-seed error in the log and
the app still listens — every protected route answers the 401 envelope above.
If a database is reachable but unmigrated, requests that need roles answer
500 envelopes (database errors surface through the global error middleware —
see the decision log) — run the migration step first.

### 5. Run the frontend

```powershell
cd frontend
npm install
npm run dev
```

→ http://localhost:5173. Vite proxies `/api` to `http://localhost:5000`, so
no CORS setup is needed.

### 6. Bootstrap the portal admin

Put your identity into `Portal:SeedAdmins` (semicolon-separated) — either the
Keycloak `sub` claim value or your username; both match at authorization
time, before first login, and nothing is written to the database. After
signing in once you can manage roles on every sub-app from the Role Admin
screen. Prefer `sub` values in any shared environment: usernames can be
recycled to a different person, a `sub` cannot.

## Testing & coverage

Backend (no Docker needed):

```powershell
dotnet test backend/GTS.Portal.sln
```

164 tests (33 Weather, 24 Core, 107 Api). Coverage with the gate:

```powershell
dotnet test backend/GTS.Portal.sln -c Release --collect:"XPlat Code Coverage" --settings backend/coverage.runsettings --results-directory backend/TestResults
pwsh scripts/check-coverage.ps1 -ReportsPath backend/TestResults
```

The checker unions the per-project cobertura reports and enforces the floors
once, repo-wide: **80% statements/lines, 75% branches, 80% functions**
(exit 0 pass, 1 floor missed, 2 misconfiguration). Current numbers:
**97.1% / 85.9% / 95.5%**. It also prints the critical-surface classes
(permission resolution, auth policies) against the 95% target — reported
every run, **not yet gated** (follow-up recorded in the decision log).

Frontend:

```powershell
cd frontend
npm test -- --run          # 148 tests
npm run test -- --coverage # floors 80/75/80/80 live in vite.config.ts
```

Current coverage: **94.85% statements / 89.26% branches / 94.7% functions /
96.56% lines**. A threshold violation exits non-zero.

`npm run lint` (oxlint) and `npm run build` must also pass — lint exits 0
with five react-fast-refresh advisory warnings; the build is warning-free.

## CI

[`.github/workflows/ci.yml`](.github/workflows/ci.yml) runs on push/PR to
`master`:

- **backend** — restore → `dotnet build -c Release -warnaserror` (zero
  warnings enforced) → tests with coverage → `check-coverage.ps1` gate →
  coverage artifact.
- **frontend** — `npm ci` → lint → vitest with coverage (thresholds gate) →
  `npm run build` → coverage artifact.
- **e2e** — skeleton only, manual-dispatch-only, and it **fails on purpose**
  until Task 14 wires Playwright + the compose stack.

**Prerequisite before the first GitHub run:** the `ARTIFACTORY_NPM_TOKEN`
repository secret (an Artifactory identity token with npm read scope) must
exist — without it every `npm ci` 401s and the frontend job fails. Once the
repo is pushed, branch protection must mark `backend` and `frontend` as
required status checks for the "block merge on failure" clause to be real.

## Known limitations (iteration one)

- **No Docker infrastructure yet** — `docker-compose.yml` and the Keycloak
  realm import do not exist, so auth and the database are unconfirmed
  against a real Postgres/Keycloak. The integration suite runs on EF
  InMemory over the real pipeline; the real-database pass (unique-index
  race on concurrent role upserts, `timestamptz` handling) is deferred to
  the Docker-gated window.
- **E2E pending** (Playwright, Task 14); likewise stylelint, axe
  accessibility scans and Lighthouse CI — none of that tooling is installed
  yet, and CI deliberately does not reference it.
- **No PWA/offline support**, by explicit non-goal.
- **No deployment manifests** — configuration is P6M-shaped (providers only,
  Key Vault on P6M), but nothing deploys anywhere yet.
- **No rate limiting in the app itself** — design §7 places it at the
  gateway; deferred to the P6M gateway, with a recorded condition for any
  gateway-less deployment (final-review dispositions in the decision log).
- **Role Admin grants take the Keycloak `sub` value.** A username typed into
  the grant form creates a grant that never matches the target's token (the
  screen's helper text warns about this). The separate `Portal:SeedAdmins`
  config does accept usernames for local convenience.
- **.NET 8 is past EOL (2026-11-10).** Staying on 8.0.x is deliberate for
  iteration one; the net8→net10 move is a recorded follow-up.
- The frontend builds its Ashley auth surface over `react-oidc-context` +
  `oidc-client-ts` because `@ashley/auth-react` does not resolve in the
  feed; the hook names match the package's documented surface, so the swap
  is mechanical.

## Where to look

| Document | Contents |
|---|---|
| [`docs/design.md`](docs/design.md) | Authoritative spec: architecture, auth model, weather sub-app, screens, errors, testing, config |
| [`docs/decision-log-addendum.md`](docs/decision-log-addendum.md) | Every deliberate deviation from the spec, task by task |
| [`docs/plans/2026-11-14-portal-weather-iteration-1.md`](docs/plans/2026-11-14-portal-weather-iteration-1.md) | The iteration-one implementation plan (task list and gates) |
