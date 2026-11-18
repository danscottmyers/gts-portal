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

> **Status — iteration one, Docker stack live-verified.** The plan-Task-2
> local infrastructure exists and runs on this workstation (2026-11-18):
> `docker-compose.yml` (Postgres 16 + Keycloak 26.8.2, dev realm import) is
> up via `docker compose up -d` (db healthy), the realm imports, discovery
> answers 200, the EF migrations apply against the real Postgres container,
> and the API round-trips a real Keycloak JWT through `/me` (200). The
> commands below are the ones that were run. Only the steps that still need
> something not yet built — the Playwright E2E run, the CI live run — keep
> the **⏳** marker.

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 8.0.x | `global.json` pins `8.0.428` (`rollForward: latestFeature`) |
| Node.js | 24.x | matches CI (`node-version: 24`); npm 11 |
| Git | any recent | |
| Docker-compatible engine | Docker Desktop or Rancher Desktop | Runs the dev stack (`docker compose up -d`): the Postgres + Keycloak containers. **Rancher Desktop gotcha:** with `pathManagementStrategy: manual` its CLI is **not on PATH by default** — add `%LOCALAPPDATA%\Programs\Rancher Desktop\resources\resources\win32\bin` to your PATH (verified: `docker compose` works from that directory alone; new shells only). |
| WSL2 (Windows only) | any recent | Required under Docker Desktop and Rancher Desktop alike. `wsl --install --no-distribution` enables the Virtual Machine Platform without installing a distro — **a reboot is required** before the engine can start. |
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
├── docker-compose.yml                 # dev stack: Postgres 16 + Keycloak 26.8.2 (restart: unless-stopped)
├── keycloak/import/                   # dev realm: gts-portal-dev-realm.json (imported on first start)
├── scripts/check-coverage.ps1         # backend coverage gate
└── .github/workflows/ci.yml
```

Design §5 also sketches `docker-compose.yml` and `keycloak/import/` — both
exist now (plan Task 2, live-verified). The design sketch's repo-root
`db/migrations/` folder stays superseded for the same reason as its
`tests/` folder: EF migrations are compiled C# and live at
`backend/src/Portal.Core/Migrations/`, applied with
`dotnet ef database update` (quick-start step 2).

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
| `Portal:SeedAdmins` | Semicolon-separated Keycloak user IDs (or usernames) that bootstrap portal-admin | `dev-admin` — the compose realm's seeded dev user is the portal admin out of the box; put your own identity here (uncommitted override) for real development |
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

### 2. Database

Migrations **are applied automatically at API startup**, ahead of registry
seeding — starting the backend (step 4) after `docker compose up -d` is the
whole database bootstrap. The manual tool path below is therefore
VESTIGIAL with auto-migrate on — it is kept as an explicit fallback
(debugging a half-applied schema, or a scripted environment that must not
rely on boot-time behavior):

```powershell
cd backend
dotnet tool restore    # dotnet-ef 8.0.34 — the tool manifest lives in backend/.config, so this MUST run from backend/
dotnet ef database update --project src/Portal.Core --startup-project src/Portal.Api
```

Both commands verified against the running container (2026-11-18): the
restore is clean and the migrations apply. Registry seeding (the
`sub_applications` rows) runs at API startup after the migrations and
**tolerates a missing database**: each stage logs an error and the host
still boots.

### 3. Keycloak

`docker compose up -d` also starts Keycloak **26.8.2**
(`quay.io/keycloak/keycloak:26.8.2` — a pinned 26.x patch, not the plan's
floating `26.0` tag), which imports the dev realm from
`keycloak/import/gts-portal-dev-realm.json` on first start. The realm
provides the OIDC endpoints at `http://localhost:8080/realms/gts-portal-dev`
with client `gts-portal` (PKCE) and a seeded dev user `dev-admin` /
`dev-password` for first login — `dev-admin` is the `Portal:SeedAdmins`
default, so the first sign-in is already the portal admin. Until Keycloak is
up, protected endpoints answer with the standard 401 envelope — by design,
not a bug:

```json
{"error":{"code":"AUTH_UNAUTHENTICATED","message":"Please check your login credentials and try again."},"meta":{"timestamp":"2026-11-17T17:44:36.376Z","version":"v1","requestId":"…"}}
```

**Changing the realm:** the import strategy is `IGNORE_EXISTING` — an
existing realm is never overwritten on restart, so edits to
`keycloak/import/gts-portal-dev-realm.json` do **not** reach a running
stack. Recreate the container to re-import:
`docker compose up -d --force-recreate keycloak` (the dev realm's data store
lives inside the container — there is no Keycloak volume — so any recreation
starts fresh from the import file; the log line `Realm 'gts-portal-dev'
imported` confirms it). Note that `docker compose down -v` wipes the portal
DB **and** the Keycloak data: after it, just start the backend again —
migrations and registry seeding (plus the `SeedAdmins` config) re-apply at
the next API start; `dotnet ef database update` (from `backend/`) works too.
(A plain `docker compose down` keeps the DB volume but
also resets Keycloak, for the same no-volume reason.)

### 4. Run the backend

```powershell
dotnet run --project backend/src/Portal.Api
```

→ http://localhost:5000 (the `http` launch profile, Development environment).
Without Postgres/Keycloak up you will see TWO error lines in the log — the
migrate failure, then the seed failure (each stage logs its own distinct
Error line) — and the app still listens: every protected route answers the
401 envelope above. With an unreachable database, requests that need roles
answer 500 envelopes (database errors surface through the global error
middleware — see the decision log): start the stack and restart the backend,
and the migrate-then-seed re-applies.

### 5. Run the frontend

```powershell
cd frontend
npm install
npm run dev
```

→ http://localhost:5173. Vite proxies `/api` to `http://localhost:5000`, so
no CORS setup is needed.

### 6. Bootstrap the portal admin

The committed dev default already ships `Portal:SeedAdmins: dev-admin`, so
the compose realm's seeded user is the portal admin — nothing to do on the
local stack. For your own identity (and any shared environment), put it into
`Portal:SeedAdmins` (semicolon-separated) — either the Keycloak `sub` claim
value or your username; both match at authorization time, before first
login, and nothing is written to the database. After signing in once you can
manage roles on every sub-app from the Role Admin screen. Prefer `sub`
values in any shared environment: usernames can be recycled to a different
person, a `sub` cannot.

## Testing & coverage

Backend, no Docker needed (the plain suite — the documented default, and
what CI's `backend` job runs):

```powershell
dotnet test backend/GTS.Portal.sln --filter "RequiresDocker!=true"
```

164 tests (33 Weather, 24 Core, 107 Api). The five Docker-gated
real-Postgres confirmation tests are excluded by that filter; they run
separately and need a running engine (~1 min — one throwaway
Testcontainers Postgres on a random port; the compose dev stack's 5432 is
never touched):

```powershell
dotnet test backend/tests/Portal.Api.Tests --filter "RequiresDocker=true"
```

5 tests: auto-migrate + seed, unique-index enforcement, the `timestamptz`
round-trip, grant/revoke/audit over real SQL, and the concurrent-PUT race.
Without a running engine those five fail at container start — so the
unfiltered run (`dotnet test backend/GTS.Portal.sln`, 169 tests) requires
Docker too; on a Docker-less machine stick to the filtered default above.

Coverage with the gate:

```powershell
dotnet test backend/GTS.Portal.sln --filter "RequiresDocker!=true" -c Release --collect:"XPlat Code Coverage" --settings backend/coverage.runsettings --results-directory backend/TestResults
pwsh scripts/check-coverage.ps1 -ReportsPath backend/TestResults
```

The checker unions the per-project cobertura reports and enforces the floors
once, repo-wide: **80% statements/lines, 75% branches, 80% functions**
(exit 0 pass, 1 floor missed, 2 misconfiguration). Current numbers:
**96.9% / 86.0% / 95.5%** (the filtered run above — the Docker-gated
confirmation tests are not collected here; coverage floors stay enforced
once, repo-wide). It also prints the critical-surface classes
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
  warnings enforced) → tests with coverage, filtered to
  `RequiresDocker!=true` (no Docker required — the five Docker-gated
  real-Postgres tests are excluded) → `check-coverage.ps1` gate → coverage
  artifact.
- **backend-real-postgres** — the same build steps → the five Docker-gated
  real-Postgres tests (`--filter "RequiresDocker=true"`). GitHub's
  ubuntu runners ship a Docker engine, so the confirmation suite runs on
  every PR; coverage floors are enforced once, in the `backend` job.
- **frontend** — `npm ci` → lint → vitest with coverage (thresholds gate) →
  `npm run build` → coverage artifact.
- **e2e** — ⏳ pending (Task 14): skeleton only, manual-dispatch-only, and it
  **fails on purpose** until Task 14 wires Playwright + the compose stack.

**Prerequisite before the first GitHub run:** the `ARTIFACTORY_NPM_TOKEN`
repository secret (an Artifactory identity token with npm read scope) must
exist — without it every `npm ci` 401s and the frontend job fails. Once the
repo is pushed, branch protection must mark `backend`,
`backend-real-postgres` and `frontend` as required status checks for the
"block merge on failure" clause to be real.

## Known limitations (iteration one)

- **`directAccessGrantsEnabled: true` on the dev-realm client** — the direct
  grant (password) flow exists purely as a local-dev convenience for scripted
  token minting (the verification snippets in this README use it). It
  weakens the OIDC posture and **must not reach any non-local realm**: the
  production posture is Keycloak `start` mode with real configuration behind
  TLS (the authentication standard forbids HTTP authentication endpoints);
  this realm answers only at `http://localhost:8080`.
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
