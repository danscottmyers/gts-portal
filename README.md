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

> **Status — iteration one, Docker stack and E2E live-verified.** The
> plan-Task-2 local infrastructure exists and runs on this workstation
> (2026-11-18): `docker-compose.yml` (Postgres 16 + Keycloak 26.8.2, dev
> realm import) is up via `docker compose up -d` (db healthy), the realm
> imports, discovery answers 200, the EF migrations apply against the real
> Postgres container, the API round-trips a real Keycloak JWT through `/me`
> (200), and the **Playwright E2E suite, axe scans, stylelint and Lighthouse
> all run green against that stack** (35 E2E runs across five
> browser/viewport projects; Lighthouse 100/100/100). The commands below are
> the ones that were run. Only the **CI live run** still needs something not
> yet possible locally (a push to GitHub) and keeps the **⏳** marker.

## Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 8.0.x | `global.json` pins `8.0.428` (`rollForward: latestFeature`) at `%LOCALAPPDATA%\Microsoft\dotnet`. **Gotcha:** a `dotnet.exe` on the PATH WITHOUT an SDK (e.g. `C:\Program Files\dotnet`) passes `Get-Command dotnet` and then fails every `dotnet` command with "No .NET SDKs were found" — prepend `%LOCALAPPDATA%\Microsoft\dotnet` to your PATH (the dev scripts do this repair themselves; verified 2026-12-01). |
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
│       ├── e2e/                       # Playwright specs + shared helpers (real-stack journeys)
│       ├── tools/stylelint/           # repo-local gts-indent-2-spaces plugin
│       └── test/                      # vitest setup
│   (plus playwright.config.ts, .stylelintrc.json, lighthouserc.json)
├── docs/                              # design.md, decision-log-addendum.md, plans/
├── docker-compose.yml                 # dev stack: Postgres 16 + Keycloak 26.8.2 (restart: unless-stopped)
├── Dockerfile                         # the single P6M PlatformApplication image (SPA merged into the API)
├── .dockerignore                      # build-context filter (node_modules, bin/obj, test artifacts stay out)
├── keycloak/import/                   # dev realm: gts-portal-dev-realm.json (imported on first start)
├── scripts/check-coverage.ps1         # backend coverage gate
├── scripts/run-e2e.ps1                # E2E orchestration: compose-if-down, API, Vite, Playwright
├── scripts/run-lighthouse.ps1         # Lighthouse: build with OIDC env, assert >= 90/category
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

The frontend reads its OIDC values at RUNTIME from the public
`GET /api/v1/config` endpoint (the backend answers them from the SAME
`Authentication:Keycloak:*` configuration keys — one source of truth). The
committed `frontend/.env.development` values (`VITE_OIDC_AUTHORITY` /
`VITE_OIDC_CLIENT_ID`) are only the FALLBACK used when the endpoint is
unreachable; a production build succeeds with no `VITE_*` env set (see the
decision log, 2026-12-01).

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

→ http://localhost:5000 (the `http` launch profile, Development environment;
the profile ALSO binds `http://localhost:8081` so the readiness probe can be
exercised locally — `curl http://localhost:8081/health/readiness`).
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

211 tests (33 Weather, 54 Core, 124 Api — the 2026-12-01 platform-readiness
work added the connection-string resolver tests to Core and the config/
health/merged-serve suites to Api; the 2026-12-02 review fixes added the
partial-injection message and escape-quoting cases). The five Docker-gated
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
unfiltered run (`dotnet test backend/GTS.Portal.sln`, 216 tests) requires
Docker too; on a Docker-less machine stick to the filtered default above.

Coverage with the gate:

```powershell
dotnet test backend/GTS.Portal.sln --filter "RequiresDocker!=true" -c Release --collect:"XPlat Code Coverage" --settings backend/coverage.runsettings --results-directory backend/TestResults
pwsh scripts/check-coverage.ps1 -ReportsPath backend/TestResults
```

The checker unions the per-project cobertura reports and enforces the floors
once, repo-wide: **80% statements/lines, 75% branches, 80% functions**
(exit 0 pass, 1 floor missed, 2 misconfiguration). Current numbers:
**96.0% / 87.5% / 95.5%** (the filtered run above - the Docker-gated
confirmation tests are not collected here; coverage floors stay enforced
once, repo-wide). It also prints the critical-surface classes
(permission resolution, auth policies) against the 95% target — reported
every run, **not yet gated** (follow-up recorded in the decision log).

Frontend:

```powershell
cd frontend
npm test -- --run          # 158 tests
npm run test -- --coverage # floors 80/75/80/80 live in vite.config.ts
```

Current coverage: **94.94% statements / 89.19% branches / 94.5% functions /
96.56% lines**. A threshold violation exits non-zero.

`npm run lint` (oxlint), `npm run stylelint` and `npm run build` must also
pass - lint exits 0 with five react-fast-refresh advisory warnings; stylelint
and the build are clean. Stylelint enforces the ads stylesheet's rules:
`ads-` BEM class naming (block `__`element `--`modifier), **no raw color
values outside the `:root` token block** (hex, `rgb(a)`, `hsl(a)`,
`color-mix`, `hwb` - the token block is the one exempt region; raw layout
lengths are deliberately allowed, see the decision log), no `!important`,
and two-space indentation (the last via the repo-local
[`frontend/tools/stylelint/gts-indent-2-spaces.mjs`](frontend/tools/stylelint/gts-indent-2-spaces.mjs)
plugin, because core stylelint dropped its formatting rules in v16 and the
stylistic config package is not on the org npm feed).

## E2E + accessibility + Lighthouse

The Playwright suite is the iteration's first full-stack test: real
Keycloak sign-in (PKCE in the visible browser page), real API, real
Postgres roles, real NWS/Census upstreams. It assumes a RUNNING stack and
starts nothing itself; `scripts/run-e2e.ps1` orchestrates that (compose
if down, API and Vite if not listening, Playwright, then stops only what
it started):

```powershell
# from the repo root (or: cd frontend; npm run e2e:stack)
pwsh scripts/run-e2e.ps1                       # full matrix
pwsh scripts/run-e2e.ps1 -- --project=desktop-chromium --headed
```

- Matrix: desktop 1280x800 on **Chromium, Firefox and WebKit**; iPhone 13
  (390x844) on **Chromium and WebKit** - five projects, one shared
  `signIn` journey each run. 35 passing runs, 5 viewport-conditional
  skips (the hamburger test runs on mobile projects only and its
  desktop-nav counterpart on desktop projects only).
- Specs: `e2e/portal.spec.ts` (signed-out gate, Home card + role badge,
  404, hamburger/inline nav), `e2e/weather.spec.ts` (mocked browser
  geolocation driving the real `useGeolocation` seam; denied-geolocation
  search fallback including the no-results state), `e2e/role-admin.spec.ts`
  (grant settles, two-step revoke removes).
- The geolocation **mock** is Playwright's context-level
  `geolocation` + `grantPermissions(['geolocation'])`; the app reads
  `navigator.geolocation` at call time, so the browser mock drives the
  real seam. Bentonville (36.3525, -94.2188) is the mocked position.
- The **search** fallback must use a street address
  (`1400 SE Walton Blvd, Bentonville, AR`): the Census geocoder's
  one-line-address API only matches street addresses, so a bare city name
  is the app's no-results state (asserted too), not a failure.
- **axe** scans ride the specs (`@axe-core/playwright`, zero-CRITICAL
  policy, WCAG 2.x A/AA tag set) on Home, Weather (both report states),
  Role Admin and the 404; every violation of any impact is attached to
  the HTML report. `@axe-core/playwright` is pinned to exactly **4.12.1**
  until upstream ships axe-core#5561 - see the decision log (axe 4.14
  reads the `ariaLabelledByElements` reflection property, which crashes
  the Firefox 159 content process).
- **Lighthouse** runs against the built static bundle (the signed-out
  shell is the honest surface: the app fires no API call before
  sign-in). `pwsh scripts/run-lighthouse.ps1` builds with the OIDC env
  baked in and asserts per `frontend/lighthouserc.json`:
  performance/accessibility/best-practices >= 90, measured
  **100/100/100**. (The env values are the boot FALLBACK for the measured
  static bundle: under `vite preview` the /api/v1/config fetch fails — no
  API running — and the SPA falls back to the baked env, exactly as a
  `vite preview` smoke test would; a build without env no longer crashes,
  it boots into the config-error surface instead.)

## Container image (P6M PlatformApplication)

The repo root `Dockerfile` builds the ONE image the platform deploys
(Ashley Deployment Standards v2.1.2): stage 1 builds the SPA on
`node:24-alpine`, stage 2 publishes the API on the dotnet 8 SDK, stage 3
merges both into `aspnet:8.0` at `/app` with `frontend/dist` → `/app/wwwroot`,
running as the image's non-root `app` user (uid 1654). CI builds
`linux/amd64` + `linux/arm64` with buildx; a local build is single-arch:

```powershell
# --secret mounts your ~/.npmrc (registry + token) into the npm ci layer —
# the token is never a build arg, never in a layer, never in build output.
# The lockfile resolves ONLY against the Ashley Artifactory feed (supply-
# chain policy); the mounted .npmrc must point at it.
docker build --secret "id=npmrc,src=$env:USERPROFILE\.npmrc" -t gts-portal:latest .
```

The image bakes nothing environment-specific: ports, health, OIDC and the
database all arrive at RUNTIME.

| Concern | Contract | Who sets it |
|---|---|---|
| App port | `ASPNETCORE_URLS` binding `http://+:8080` (0.0.0.0) | the image (`ENV`), overridable per env |
| Health port | second `ASPNETCORE_URLS` binding `http://+:8081`; `/health/readiness` served ONLY there (plain 200, no auth, no envelope); on the app port the path is NOT routed | the image + config key `HealthChecks:Port` (default `8081`) — keep the two in sync |
| SPA OIDC config | `GET /api/v1/config` (public, envelope) answers `{ authority, clientId }` from `Authentication:Keycloak:*` | per-env config (P6M `spec.config`) |
| Database | `PORTAL_HOST`/`PORTAL_PORT`/`PORTAL_DBNAME`/`PORTAL_USERNAME`/`PORTAL_PASSWORD` env vars assembled by the app (`resourceName: portal` CNPG grant); `ConnectionStrings:Portal` is the local-dev fallback | the platform's backing-service injection |
| Weather user agent | `Weather__NwsUserAgent` — REQUIRED (options validation fails the boot without it) | per-env config (P6M `spec.config` / Key Vault) |
| Keycloak | `Authentication__Keycloak__Authority` / `__Audience` / `__ClientId` | per-env config |

Local smoke run (the API boots without a database — the seeder logs its
failure non-fatally and the readiness probe stays healthy):

```powershell
docker run --rm -p 8080:8080 -p 8081:8081 `
  -e Weather__NwsUserAgent='GTS-Portal-Weather/0.1 (local; contact@example.gov)' `
  -e Authentication__Keycloak__Authority='http://localhost:8080/realms/gts-portal-dev' `
  -e Authentication__Keycloak__Audience='gts-portal' `
  -e Authentication__Keycloak__ClientId='gts-portal' `
  gts-portal:latest
# then: http://localhost:8081/health/readiness -> 200 Healthy (plain text)
#       http://localhost:8080/                -> the SPA shell
#       http://localhost:8080/api/v1/me       -> 401 envelope
#       http://localhost:8080/api/v1/nope     -> plain 404 (never index.html)
```

`readOnlyRootFilesystem: true` is safe: the app writes nothing outside
`/tmp` (static files are read, DataProtection is unused on the JWT-bearer
path, logging is console-only) — verified with `docker run --read-only
--tmpfs /tmp`. The full contract narrative lives in the decision log
(2026-12-01 entries).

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
- **e2e** — full Playwright matrix against a REAL stack, **dispatch-only
  for iteration one**: a `postgres:16-alpine` service container, Keycloak
  26.8.2 started as a step-launched container with the repo's dev realm
  mounted (GitHub service containers cannot pass `start-dev
  --import-realm` arguments), the built API and the Vite dev server in
  the background, then `npx playwright test`. Report + traces upload on
  failure. The first push validates the job live; promoting it to
  `pull_request` afterwards is a branch-protection/settings change. The
  axe scans ride this job (they are embedded in the E2E specs) and so
  inherit its gating.
- **lighthouse** — dispatch-only, `continue-on-error` **advisory for
  iteration one**: Lighthouse CI over the built bundle, asserting the same
  >= 90 floors as the local script. Local runs measure 100/100/100; the
  job stays advisory until the numbers are seen on shared CI runners.

**Prerequisite before the first GitHub run:** the `ARTIFACTORY_NPM_TOKEN`
repository secret (an Artifactory identity token with npm read scope) must
exist — without it every `npm ci` 401s and the frontend job fails. Once the
repo is pushed, branch protection must mark `backend`,
`backend-real-postgres` and `frontend` as required status checks for the
"block merge on failure" clause to be real.

## P6M deployment (a1p-apps dev)

The platform manifests and the deployment pipeline are **Phase 2 (2026-12-01)**:
`.platform/kubernetes/` (base + `dev`/`stg`/`prd` overlays) and
[`.github/workflows/build.yaml`](.github/workflows/build.yaml) /
[`promote.yaml`](.github/workflows/promote.yaml), written against the Ashley
Deployment Standards v2.1.2. Everything below the first deploy is **pending
org-side onboarding** — the checklist at the end of this section is the gate.

### What deploys where

ONE PlatformApplication (`gts-portal`, namespace `gts-portal`) to the
`a1p-apps` org's **dev** cluster (`a1p-apps-dev-<region>`, hostnames end
`.a1p6m.run`). The single image serves the merged SPA + API (see "Container
image"); there is no second app. The merge→deploy flow (standards §9a):

```
merge to master
  -> build.yaml: version cut (root VERSION file) -> multi-arch image pushed
     to ashleyfurniture.jfrog.io/a1p-apps-docker-local/applications/gts-portal
     -> GitHub release v<version> carrying digest.txt
     -> digest dispatched for environment dev
  -> a1p-apps/.platform pins the digest in kubernetes/gts-portal/dev/kustomization.yaml
  -> Argo syncs; kustomize replaces the `gts-portal:latest` SHORT placeholder
     in spec.deployment.image (the images path is wired in
     base/application_customizations.yaml)
```

The digest pin matches by exact string: the image placeholder in
`base/application.yaml`, the `kubernetes/gts-portal` folder in the org
`.platform` repo, the dispatch's `directory-name`/`image-name`, and the
workflows' `IMAGE_NAME` must all equal `gts-portal`. Reproduced locally per
standards §9a (see the decision log entry).

Recovery note: the version cut runs **before** the image build — a failed
image job leaves the bump commit and `v<version>` tag behind. Recovery is
delete the tag and re-run the workflow (the re-run cuts the next patch
version from the already-bumped `VERSION`).

### Platform contract (what the manifest sets)

| Concern | Value | Why |
|---|---|---|
| Ports | `ASPNETCORE_URLS: "http://+:8080;http://+:8081"`; `deployment.ports` 8080/8081; `readinessProbe` 8081 `/health/readiness` | the platform contract; matches the image `ENV` and `HealthChecks__Port` |
| Ingress | `enabled`, `internal`, `oidc: false`, `path: /` | the app does its own OIDC (public PKCE client) — a platform proxy would be a second sign-in |
| Database | `resourceRequirements`: `postgresql` / `cnpg` / `resourceName: portal` / `dbName: "gts_portal"` | the platform injects `PORTAL_HOST/PORT/DBNAME/USERNAME/PASSWORD`, which `PortalConnectionString` assembles — `resourceName: portal` is a CODE contract (pinned by `PortalConnectionStringTests`) |
| CNPG sizing | dev: `instances: "1"` (throwaway dev data — the standard permits it only there), `nodeCapacityType: "on-demand"` (a database is state); stg/prd: TODO, defaults are 3 instances / 20Gi / backups on | per-env sizing lives in the patches |
| Root filesystem | `readOnlyRootFilesystem: true` | the app writes nothing outside `/tmp` (verified with `docker run --read-only --tmpfs /tmp`) |
| Placement | default (spot, both architectures) | stateless app; the image is multi-arch for exactly that |
| Autoscaling | default CPU HPA (min 2 / max 10) | stateless; JWT bearer, no server-side session state, no affinity rule needed |

### No secrets (on purpose)

The app reads **no secret environment variables today**: the SPA signs in
itself (public PKCE OIDC client), and Postgres credentials arrive from the
CNPG injection, not a vault. Per the standard's rule ("keys from the env
vars the app reads"), `spec.secrets` is **omitted entirely** — no vault is
provisioned until a real secret arrives. The tooling is staged anyway:
`scripts/keyvault-env-sync.py` (its `ALLOWED_KEYS` is empty, so any push is
refused) and a keys-only `.env.example`, with a scoped
`.platform/kubernetes/.gitignore` (`.env.*` except `.env.example`; the root
`.gitignore` keeps ignoring only bare `.env` because
`frontend/.env.development` is intentionally committed).

### Configuration keys per environment

`spec.config` in the env patches carries `ACTIVE_ENV` (platform convention
marker; the app does not read it) and will carry the per-env Keycloak values:

- `Authentication__Keycloak__Authority`, `__Audience`, `__ClientId` —
  **deliberately ABSENT until the identity team registers the client for the
  DEV1 hostname** (ticket drafted). Absent keys keep the designed failure
  mode: the API boots, `/api/v1/config` answers the `CONFIGURATION_MISSING`
  500 envelope, the SPA shell stays signed out. A placeholder value would
  look configured while pointing OIDC at a nonexistent realm.
- `Weather__NwsUserAgent` — REQUIRED (options validation fails the boot
  without it), env-neutral, set in **base**; the contact address is
  resolved — `dmyers@ashleyfurniture.com`, user-confirmed 2026-12-02, no
  placeholder remains.
- The ingress hostname is **default-generated on the first deploy** (no
  `hostnames` entry); pin it in the dev patch afterwards, read from the
  cluster's HTTPRoute — never guessed.

### Org-side prerequisites (the checklist)

- [ ] **Repository on GitHub in the `a1p-apps` org** (the repo is local-only
  until then; every CI prerequisite below assumes it).
- [ ] **`.platform` onboarding**: the platform team registers `gts-portal`
  in `a1p-apps/.platform` (folder `kubernetes/gts-portal`) and issues the
  repo secret `P6M_UPDATE_MANIFEST_TOKEN` — without onboarding the digest
  dispatch is accepted but written nowhere.
- [ ] **Org variables**: `P6M_ARTIFACTORY_HOSTNAME` (`ashleyfurniture.jfrog.io`),
  `P6M_ARTIFACTORY_PROJECT` (`a1p-apps`), `P6M_PLATFORM_DISPATCH_URL`,
  optionally `P6M_IMAGE_PLATFORMS` (defaults to `linux/amd64,linux/arm64`).
- [ ] **Org secrets**: `P6M_ARTIFACTORY_USERNAME`,
  `P6M_ARTIFACTORY_IDENTITY_TOKEN` (docker registry login). **Repo secret**:
  `ARTIFACTORY_NPM_TOKEN` (npm read scope — same secret `ci.yml` needs;
  without it the image's `npm ci` layer 401s).
- [ ] **GitHub environments** `stg` and `prd` in the repo settings, with
  approvers — `promote.yaml` targets them and fails without them.
- [ ] **Identity team**: register the Keycloak client for the DEV1 hostname
  (the authority/client-id TODO in the dev patch; the redirect URI must
  match the generated hostname exactly).
- [ ] **Key Vault admins**: on the day a real secret arrives, add the
  `spec.secrets` block with `admins` = the **owning team's Entra group
  object IDs** (display name in a trailing comment) — the platform-team
  group used by other apps must not own this app's vault.
- [x] **`Weather__NwsUserAgent` contact** — resolved (2026-12-02): the
  user-agent carries `contact: dmyers@ashleyfurniture.com` (user-confirmed);
  no placeholder remains.

### After the first deploy (verify, don't assume)

Dispatch accepted (the publish job's "Update Application Manifest" step) →
digest written (`a1p-apps/.platform`, `kubernetes/gts-portal/dev`) → digest
applied (`kubectl -n gts-portal get deploy gts-portal -o
jsonpath='{.spec.template.spec.containers[*].image}'` shows `@sha256:…`) →
pods Ready on spot nodes → HTTPRoute exists → `PORTAL_*` env vars present
(`kubectl -n gts-portal exec deploy/gts-portal -- env | grep PORTAL`, names
only) → `/health/readiness` answers 200 without auth. Allow minutes; the
first deploy may briefly CrashLoop or stay un-Routing while CNPG provisions
and the digest pin lands. Fields to re-confirm against the live CRD at
verify time: `deployment.readOnlyRootFilesystem` (present in the crds-skill
capture from a different org's cluster) and the CNPG parameter names via
`kubectl get resourcecapability -o yaml`.

## Known limitations (iteration one)

- **`directAccessGrantsEnabled: true` on the dev-realm client** — the direct
  grant (password) flow exists purely as a local-dev convenience for scripted
  token minting (the verification snippets in this README use it). It
  weakens the OIDC posture and **must not reach any non-local realm**: the
  production posture is Keycloak `start` mode with real configuration behind
  TLS (the authentication standard forbids HTTP authentication endpoints);
  this realm answers only at `http://localhost:8080`.
- **E2E/a11y/Lighthouse are locally validated but not yet CI-live.** The
  Playwright suite (35 passing runs across five browser/viewport projects),
  the axe scans (zero criticals) and Lighthouse (100/100/100) all run green
  against the local stack on this workstation; the CI `e2e`/`lighthouse`
  jobs are dispatch-gated and advisory respectively, so **the first push to
  GitHub is their live validation**. The axe scan rides `@axe-core/playwright`
  pinned to exactly 4.12.1 until axe-core#5561 ships (see the decision log),
  and the geolocation-denied path is stubbed at the `navigator.geolocation`
  seam on Firefox only (its headless permission prompt pends forever).
- **No PWA/offline support**, by explicit non-goal.
- **The P6M manifests and CI pipeline are in; the first deploy is not.**
  Phase 2 (2026-12-01) added `.platform/kubernetes/` and the
  `build`/`promote` workflows on top of the app-side readiness (Dockerfile,
  merged serve, runtime config, health port, CNPG env support); what still
  gates an actual deployment is the org-side onboarding checklist in
  "P6M deployment (a1p-apps dev)" - nothing has deployed anywhere yet.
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
