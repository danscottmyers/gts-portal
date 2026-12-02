# Decision Log Addendum — backend scaffold

Supplements the decision log in `docs/design.md`. Each entry records where the
Task 3 implementation deliberately diverged from the design doc, or locked in
a consequential choice ahead of the task that depends on it.

## 2026-11-16 — Test projects live at `backend/tests/`

Design doc §5 shows a repo-root `tests/` tree. The backend scaffold instead
placed the three xUnit projects at `backend/tests/`, mirroring
`backend/src/`, so that `backend/GTS.Portal.sln` owns both halves of the
backend tree and project references resolve without crossing a solution
boundary. Frontend unit tests will be colocated next to the code they cover
in `frontend/src/**/__tests__/`, and Playwright e2e tests will live in
`frontend/e2e/`, per the implementation plan — not at the repo-root `tests/`
shown in the design doc.

## 2026-11-16 — `Portal.Api.Tests` carries no EF design-time package

`Microsoft.EntityFrameworkCore.Design` is referenced only by `Portal.Api`
(`PrivateAssets=all`). The API test project relies on the EF runtime packages
(Core/Relational/Npgsql provider) transitively through that reference; the
design-time package itself does not flow because it is PrivateAssets=all.
This suffices for `dotnet ef` commands run from the host
project; if design-time commands ever need to run from the test project, the
package gets added there explicitly at that point.

## 2026-11-16 — EF design-time factory lives in `Portal.Core`

Task 4 introduces the shared `DbContext` and its design-time factory
(`IDesignTimeDbContextFactory`). The factory will live in `Portal.Core` so
`dotnet ef` can run against Core directly, without booting the API host or a
DI container. To let the factory call `UseNpgsql`,
`Npgsql.EntityFrameworkCore.PostgreSQL` was added to `Portal.Core` with
`PrivateAssets="all"`: the provider is available inside Core (design-time
factory, migrations) but does not leak to Core's consumers — `Portal.Api`
continues to reference the provider directly, as the host owns the runtime
connection configuration.

## 2026-11-16 — Schema naming and migration placement (Task 4)

Task 4's spec review settled three deliberate divergences from design doc §6:

- **Migrations live in `src/Portal.Core/Migrations/`**, not the design doc's
  repo-root `db/migrations/`. EF Core migrations are compiled C# (migration
  classes plus the model snapshot) and must live inside a compiled assembly
  for `dotnet ef` and later `Database.Migrate()` to load them, so a loose
  SQL-files folder is not viable for the EF approach.
- **Roles are stored as integer (EF's enum mapping)** rather than the sketch's
  quoted strings (`'viewer'`, `'contributor'`, `'admin'`). Numeric ordering
  preserves the Viewer < Contributor < Admin hierarchy in SQL
  (`ORDER BY role DESC`); lexicographic ordering would rank `'viewer'` above
  `'admin'` and silently resolve the wrong effective role.
- **Table names match design doc §6 exactly** (`sub_applications`,
  `user_sub_app_roles`, `audit_log`) via explicit `ToTable` calls. Column
  names follow the sketch's snake_case style with CLR-name-derived
  spellings (`sub_application_id`, `occurred_at`) — the sketch's shorthand
  wrote `sub_app_id` and `timestamp`. C# property names stay idiomatic
  PascalCase; FK and index names remain EF-default.

## 2026-11-16 — `Portal.Core` references the EF Relational package at runtime

The snake_case alignment above made `OnModelCreating` call relational model
APIs (`ToTable`, `HasColumnName`), which live in
`Microsoft.EntityFrameworkCore.Relational`. Until then Core had picked that
assembly up only transitively through `Npgsql.EntityFrameworkCore.PostgreSQL`,
and because that reference is `PrivateAssets="all"`, Relational never flowed
to Core's consumers — the first InMemory test run after the change failed
with a `FileNotFoundException` for it. The Relational package is therefore
now a direct, version-less runtime dependency of `Portal.Core` (CPM-pinned
8.0.34). Npgsql itself remains PrivateAssets — the design-time factory and
the migration snapshot only, with `Portal.Api` referencing the provider
directly. This supersedes the design-time-only posture recorded in the
Task 3-era entry above.

## 2026-11-16 — Response envelope meta and middleware behavior (Task 5)

Three consequential choices locked in with the API response envelope and
`GlobalErrorMiddleware`:

- **`meta.timestamp` is serialized as a pre-formatted string** in exactly
  `yyyy-MM-ddTHH:mm:ss.fffZ` (invariant culture, UTC, always three fractional
  digits). System.Text.Json's default DateTime writer emits a round-trippable
  form that drops the fractional part entirely when the milliseconds happen to
  be zero, which the Ashley API standard's fixed shape forbids; storing the
  already-formatted string in `EnvelopeMeta` pins the contract in the type
  system instead of in a serializer option. Kind handling mirrors the
  write-side UTC contract (`PortalDbContext.NormalizeOnWrite`): Unspecified is
  treated as UTC, Local is converted, Utc passes through.
- **Unmatched routes keep the plain framework 404** — the global error
  middleware is not a response-shaping middleware, and no fallback endpoint
  wraps 404s in the envelope. Every real endpoint will envelope its own
  responses as it lands (Tasks 6/7/9); if a decision is later made to wrap
  404s too, that is a deliberate change, not drift.
- **`requestId` rule**: the value comes from `HttpContext.TraceIdentifier`
  verbatim (so it matches what the hosting logs emit for the same request);
  when no trace identifier is available, an id is minted once as
  `req_` + 32 hex chars — the `req_` prefix consistently marks minted ids. The
  mint happens in exactly one place (`EnvelopeMeta.NormalizeRequestId`) and is
  threaded into both the error log line and the error envelope, so they can
  never carry different ids.

The same middleware also carves client-disconnect failures out of the 500
path: an aborted request, or an `OperationCanceledException` bound to the
request's own abort token, is logged at Debug and rethrown to the server
rather than answered with an envelope nobody will read — while cancellation
from any other source stays an unexpected exception and becomes the safe 500.

## 2026-11-16 — Keycloak auth, seed-admin policy and `/me` (Task 6)

- **`SeedAdminHostedService` dropped (authorized deviation from the plan's
  file list).** The plan called for a hosted service that writes bootstrap
  admin rows into `user_sub_app_roles` at startup. Instead,
  `SubAppRoleHandler` treats a user whose `sub` **or** `preferred_username`
  claim appears in config `Portal:SeedAdmins` (semicolon-separated, exact
  match) as a global portal admin — a synthetic role matched at policy time
  and never persisted. Rationale: the config may list usernames while the
  roles table keys by GUID `sub`; matching at policy time handles both
  shapes, is idempotent across restarts, and needs no write path or seeding
  machinery. If persistence is ever required, Task 7's role-admin endpoints
  are the natural place to revisit it. The matching logic lives in one
  shared `SeedAdminMatcher` used by both the handler and `/me` so the two
  surfaces cannot drift.
  - **Seed admins intentionally retain access to disabled sub-apps.** They
    administer the portal itself, so the synthetic grant bypasses the
    disabled check; the resolver's fail-closed invariant (missing or
    disabled sub-apps never grant access) applies to regular users only.
  - **Production guidance:** `Portal:SeedAdmins` entries should prefer `sub`
    GUIDs over usernames. A Keycloak `sub` is stable for the account's
    lifetime, while `preferred_username` values can be recycled to a
    different person — a username-based grant would then silently transfer
    portal-admin to whoever next holds the name. The username option exists
    for local dev convenience where subs are unknown ahead of first login.
- **Requirement/attribute pair share one handler.** `SubAppRoleRequirement`
  is the imperative requirement and `RequireSubAppRoleAttribute` its
  declarative twin; both implement `ISubAppRoleRequirement`, so the single
  `SubAppRoleHandler` enforces either form. Construction rejects a blank
  sub-app key and a None/unknown minimum role — the same loud-guard posture
  `IRoleResolver` applies to blank inputs, so wiring bugs fail at startup
  instead of failing per request with a 500. The minimal-API surface is
  `.RequireSubAppRole(key, minimumRole)` on `IEndpointConventionBuilder`
  (Tasks 7/9 call this).
- **JwtBearer composition.** `MapInboundClaims = false` keeps the raw
  Keycloak claim names (`sub`, `preferred_username`) deterministic for the
  handler and `/me`. `Authority`, `ValidIssuer` and `ValidAudience` come
  from configuration only; the four validations the design mandates are
  stated explicitly even though they are the framework defaults, so the
  security posture is visible rather than inherited. `RequireHttpsMetadata
  = false` is applied only under the Development environment check at
  options-registration time, so the local http realm URL works without
  committing the relaxation anywhere (the plan sketched the check against
  `app.Environment`; options are configured before the app exists, so the
  equivalent `builder.Environment` check runs where the options live).
- **401/403 envelopes come from the auth events, not the error middleware.**
  `AuthenticationEnvelopeEvents` wires JwtBearer `OnChallenge` /
  `OnForbidden` to the envelope via the existing `FailEnvelope` helper. The
  challenge suppresses the framework's bare 401 — whose `WWW-Authenticate`
  details would leak token-validation internals — and answers with the
  envelope as the whole body; the messages are the error standard's safe
  customer texts (401: "Please check your login credentials and try again.",
  403: "You don't have permission to access this."). Both writers carry a
  `HasStarted` carve-out: once headers are on the wire, no envelope can be
  written, so the challenge is left unhandled (framework default proceeds)
  and the forbidden write is skipped rather than throwing on a status
  already sent. Suppression is pinned end to end by a WebApplicationFactory
  test sending a garbage bearer token and asserting no `WWW-Authenticate`
  header reaches the wire.
- **`AUTH_UNAUTHENTICATED` is a §9 gap-fill.** Design §9's error-code list
  names only `AUTH_PERMISSION_DENIED` (403); the 401 wire code did not exist
  there. Task 6 introduces `AUTH_UNAUTHENTICATED` (401 — no token presented,
  or the token failed validation) with the exact customer message "Please
  check your login credentials and try again." Design §9 should pick this
  up the next time the doc is revised.
- **`API-Version: v1` is stamped globally for `/api/` paths** by
  `ApiVersionMiddleware` (after routing, before anything writes the
  response): challenge, error-envelope and plain-404 responses all carry it;
  non-API paths never do. The Task 5 decision that unmatched routes keep a
  plain 404 body is unchanged — only the header is added.
- **`GET /api/v1/me`** returns `{ sub, preferredUsername, isPortalAdmin,
  roles: [{ subAppKey, role }] }`, roles ordered by sub-app key, wire role
  names lowercase (`viewer|contributor|admin`) matching design.md §6.
  `isPortalAdmin` (added in review) surfaces the synthetic seed-admin grant:
  it exists only at policy time, so without it the SPA's PermissionGuard
  would lock a bootstrap admin out of the Task 13 admin screen. Stored
  `SubAppRole.None` rows (bad seed data) are filtered out — never serialized
  as `"role": "none"`. The query behind it is the new
  `IRoleResolver.GetEffectiveRolesAsync` (enabled sub-apps the user has ANY
  effective role on, default-role access included) with its own
  Portal.Core.Tests coverage.
- **Integration-test strategy (no Docker).** The authenticated success smoke
  swaps the DbContext to the InMemory provider and installs a header-driven
  test scheme as the default, so `/me` executes end to end; the anonymous
  factory deliberately keeps Program's Npgsql registration to prove the 401
  challenge path never resolves the DbContext. The InMemory swap passes an
  explicit `InMemoryDatabaseRoot` — `AddDbContext` registers scoped options
  by default, so without a shared root every scope gets its own store and a
  seed would be invisible to the request pipeline. An end-to-end 403 test
  waits for the first endpoint that carries the policy (Task 7/9 suites
  cover every endpoint's 403 path); `OnForbidden` is pinned at the unit
  level through the real `ForbiddenContext`.

## 2026-11-16 — Sub-app registry, role-admin endpoints and the clock move (Task 7)

- **`IClock` moved to `Portal.Core` (the task's "cleanest" option).** The
  weather module's `Portal.Modules.Weather.Time.IClock`/`SystemClock` moved
  to `Portal.Core.Time` so the portal's audit timestamps share the module's
  clock abstraction — one seam repo-wide; the module's files and tests
  re-target the namespace only. Registration moved from `AddWeatherModule`
  to the composition root (`Program`), alongside the other app-wide services
  (`IRoleResolver`, `SeedAdminMatcher`): the clock is no longer
  module-owned, because more than one layer now consumes it. The module
  stays self-sufficient for everything NWS-shaped; its unit tests construct
  their fakes directly and are unaffected, and the test factories'
  `RemoveAll<IClock>()` swap still lands on the one registration.
- **Registry seeding: a hosted service, seed-only, tolerant of an unusable
  database.** `RegistrySeedHostedService` (host) calls
  `DbInitializer.SeedAsync` (Core) at startup: insert-if-missing keyed by
  sub-app key, never updating an existing row (the database is the source of
  truth once populated — an operator may have disabled or renamed a sub-app,
  and a restart must not undo that), and no write at all when nothing is
  missing. `Database.Migrate()` is deliberately NOT called yet: migrations
  are not applied in the local loop, and the migrate-then-seed wiring
  belongs to the Docker-gated pass (Task 14 window). A seeding failure is
  logged at Error and startup CONTINUES — `dotnet run` without Postgres must
  still boot far enough to answer the 401 challenge (the smoke contract),
  and the request path answers database errors through the global error
  middleware's 500 envelope. Seeding on an unmigrated database fails the
  same way and is equally non-fatal.
- **The admin gate is one handler and a route-value-key requirement.**
  `RequireSubAppAdmin()` builds a policy carrying the new
  `SubAppAdminRequirement` (route-value name defaults to `key`, the segment
  every roles-management route binds). `SubAppRoleHandler` now implements
  `IAuthorizationHandler` directly and dispatches by requirement type: the
  framework's generic `AuthorizationHandler<T>` base parameterizes exactly
  ONE requirement kind (its two-generic form pairs requirements together,
  which is not what is needed), and a second handler class would duplicate
  the seed-admin short-circuit and the memoization flow for them to drift.
  The admin path is the shared evaluation flow with the minimum pinned at
  Admin and the sub-app key read from `HttpContext.Request.RouteValues` at
  policy time; a missing or blank route value fails CLOSED with no database
  call. `RequireSubAppRole` and its semantics are untouched, and the
  per-request memo is shared, so one request evaluating both policies for
  the same (user, sub-app) resolves once.
- **`GET /api/v1/subapps` shape pinned:** `{ isPortalAdmin,
  subApps: [{ key, name, icon, route, myRole }] }`, ordered by key (ordinal).
  Regular users get the enabled sub-apps they hold ANY effective role on;
  portal admins get EVERY enabled sub-app with `isPortalAdmin: true` — and
  their `myRole` stays the REAL resolved effective role, which may be null
  when they hold no grant and the app defines no default. That asymmetry is
  the designed behavior (Task 6 re-review side item): the synthetic
  config-declared grant exists only at policy time and is invisible in
  `myRole`, so the response carries `isPortalAdmin` for the SPA's Home
  filter (`myRole != null || isPortalAdmin`) and the Task 13 admin screen.
  Disabled sub-apps are hidden from everyone, seed admin included.
- **Side item 1 (Task 6 re-review): the `SubAppRole.None` filter moved into
  `IRoleResolver.GetEffectiveRolesAsync`** — the single choke point.
  `/me`'s endpoint-level filter is removed and `/subapps` inherits the
  behavior. Semantics pinned: an explicit None row WINS over the sub-app's
  default (the same precedence `ResolveAsync` applies, whose callers treat
  None as deny) and the sub-app is OMITTED — never serialized as "none" and
  never silently re-granted through the default. `/me`'s wire behavior is
  unchanged; the new Portal.Core test pins the resolver contract directly.
- **PUT/DELETE contracts pinned.** PUT validates first (both offending
  fields reported at once: `userSub` required, `role` one of
  viewer|contributor|admin — parsed case-insensitively, always emitted
  lowercase), then resolves the key: unknown key → 404 `SUB_APP_NOT_FOUND`.
  The response is the upserted assignment `{ userSub, role }` (the Task 13
  screen's round-trip data). Every successful PUT writes one `audit_log`
  row — action `role.granted`, target `key:userSub`, detail
  `{"role":"..."}` — for creates AND updates alike (the new state IS the
  grant; the design's optional "previous role" context was left out because
  the task pinned the detail shape). DELETE removes the row and writes
  `role.revoked` with the removed role in detail; revoking an ALREADY-absent
  grant is an idempotent success whose envelope carries `data: null` and
  writes NO audit row — `audit_log` records changes, not no-ops, and a false
  "revoked" row for someone who never held the role would corrupt the trail.
  Policy 403s write nothing (the endpoint never runs); design §9's "all role
  changes audited regardless of outcome" is read as "every actual role
  change", and the audit actor is always the CALLING admin, never the target
  user.
- **The roles LISTING also filters stored None rows** (`role != None` in the
  query): the wire role vocabulary has no "none", and the Role Admin screen
  grants only the three real roles. Bad seed data stays invisible there
  until the row is fixed at the database.
- **The audit actor falls back through the identity chain.** `actor_sub` is
  the caller's `sub`; a seed admin matched by `preferred_username` may carry
  no sub claim at all, so the actor falls back to the username — the audit
  row must capture the acting admin, and for that shape the username IS
  their identifier.
- **Test factories coexist with the hosted seeder.** Program's seeder runs
  at WAF host start — BEFORE a factory's own seeding — so factory fixtures
  are now ensured BY KEY (`SubAppTestSeed.EnsureSubAppAsync` /
  `EnsureRoleAsync`: add if missing, align the row otherwise, grants
  deduplicated) instead of early-returning when weather exists; the old
  suite-level early return would have silently dropped the rest of the
  fixture behind a hosted-seeded weather row. The disabled-weather fixture
  therefore ALIGNS the row's `Enabled` flag to its constructor intent rather
  than skipping. The ANONYMOUS factory removes the hosted service entirely:
  the challenge-path property it protects ("the DbContext is configured but
  never connected") concerns the request path, and letting the seeder run
  would both blur that property and write seed rows into a real local
  Postgres when one happens to be listening on 5432. A fresh
  `RegistrySeedHostedServiceTests` case pins end-to-end seeding with no
  fixture help at all.
- **The plan's PUT `delete-by-null` was dropped in favor of the explicit
  DELETE route (review addition).** The plan sketched
  `PUT .../roles { userSub, role }` where "delete-by-null removes".
  Task 7 implements `DELETE /api/v1/subapps/{key}/roles/{userSub}` instead:
  a null or absent `role` in PUT is a 400 `VALIDATION_ERROR`, and the ONLY
  revocation path is DELETE. Task 13's Role Admin screen must wire DELETE —
  never PUT-null.
- **Last-admin lockout is ACCEPTED for iteration 1 (review addition).** A
  sole DB sub-app admin may revoke or downgrade themselves; there is no
  self-targeting guard. Recovery is the config seed admins, whose grant is
  synthetic and evaluated at policy time, so no database state can lock
  them out. A guard would need a "is this the last admin" check inside the
  same transaction (racy without serializable isolation) for a scenario the
  seed-admin path already recovers from; revisit if the Role Admin UX wants
  a confirmation step.
- **The plan's Docker-gated Testcontainers suite is replaced, this
  iteration, by the InMemory WAF strategy (review addition).** The plan ran
  the endpoint suite against Testcontainers Postgres gated on
  `RequiresDocker!=true`; Docker is unavailable in the current loop, so the
  suite runs on EF InMemory over the real pipeline (the Task 6 pattern).
  Real-Postgres confirmation — notably the unique-index race on concurrent
  PUT upserts (InMemory does not enforce the unique index) and Npgsql's
  `timestamptz` handling of `audit_log.occurred_at` — is deferred to the
  Docker pass (Task 14 window).

## 2026-11-16 — Weather today-window logic and NWS client (Task 8)

Consequential choices locked in with `Portal.Modules.Weather`'s selector,
client and report mapping; each one constrains Task 9's endpoint work.

- **The per-request timeout spans the Polly retry, and its exception is NOT
  a client disconnect.** `NwsClient.SendAsync` wraps each call in a CTS
  linked to the caller's token plus `CancelAfter(TimeoutSeconds)` — the
  budget covers the whole `SendAsync`, including the retry the Polly
  pipeline performs inside it (so a hung first attempt consumes the budget;
  the retry never gets a second full window). Exception contract: a timeout
  surfaces as `OperationCanceledException`/`TaskCanceledException` bound to
  the LINKED token — not to `HttpContext.RequestAborted` — so
  `GlobalErrorMiddleware`'s client-disconnect carve-out (Task 5: cancel
  bound to the request's own token logs at Debug and propagates) does NOT
  cover it; an upstream timeout reaching the middleware would surface as a
  500. Task 9's endpoint must therefore distinguish caller-aborted
  (propagate per the Task 5 carve-out) from upstream-timeout (catch, map to
  the stale-cache fallback or a 502 envelope) rather than letting either
  become an unhandled 500.
- **Null probability-of-precipitation is mapped to 0**, not surfaced as
  null. NWS omits PoP for some periods; the design's `precipChancePct` is a
  single integer per day (max across the day's periods), so a nullable
  member would force every consumer to branch on "no estimate". The
  tradeoff is product-visible and accepted: a period with no NWS estimate
  renders as "0%" — indistinguishable from a genuine 0% — because the
  alternative (null-through to the UI as "—") buys a distinction the
  hourly strip has no place to show in iteration one.
- **`locationLabel` falls back to the literal "Selected location"** when
  the point response carries no usable `relativeLocation` city/state
  (half-labels pass through: city-only → `"Bentonville"`, state-only →
  `"AR"`). The label means "the place NWS reverse-geocoded"; when NWS
  resolved no place the user still picked a location, so an empty string or
  null was rejected as a worse UI contract than an honest neutral label.
  Frontend styling should treat it as any other label.
- **`isTomorrow` reports still carry today's-evening prose.** The detailed
  forecast comes from the first 12h period overlapping the DISPLAYED local
  day with non-empty prose. In the late-night case the displayed day is
  tomorrow, and the first overlapping 12h period is "Tonight" (18:00 today
  → 06:00 tomorrow) — its prose describes tonight's weather even though the
  hero/hourly surfaces show tomorrow. Accepted as specified (first
  overlapping period wins); if the frontend wants day-specific prose for
  `isTomorrow` reports, that is a deliberate mapping change, not drift.

## 2026-11-16 — Weather + geocoder endpoints with caching (Task 9)

- **The endpoint mapping lives in `Portal.Api`, not the module (plan
  deviation).** The plan's Task 9 file list put `WeatherEndpoints.cs` in
  `Portal.Modules.Weather`, but the envelope helpers
  (`OkEnvelope`/`FailEnvelope`) live in `Portal.Api`, and the module cannot
  reference the host without a circular reference (`Portal.Api` references
  `Portal.Modules.Weather`). The module therefore exposes everything
  NWS-shaped — `AddWeatherModule` (options + clock + cache + typed
  HttpClients + resilience), `WeatherService` (orchestration) and
  `CensusGeocoderClient` — while `Portal.Api/Endpoints/WeatherEndpoints.cs`
  maps the two routes, the wire error codes/messages and the request
  validation, mirroring `MeEndpoints`. The host still knows nothing about
  NWS internals: it sees only `WeatherService`'s result records.
- **Cache granularity: the ASSEMBLED report is cached, not the three feed
  payloads.** Design §7 names "forecasts cached 10 min"; the task allowed
  either shape. Choice: `IMemoryCache` holds (a) the parsed point→grid
  resolution for 24h and (b) the assembled `TodayWeatherReport` for
  `Weather:ReportCacheSeconds` (default 600), both keyed by the ROUNDED
  coordinate pair (the same 4-decimal invariant rounding the NWS requests
  use, so one gridpoint is one cache entry and device coordinate noise
  cannot fragment the cache). Rationale: the report IS the response — a
  fresh-cache hit then returns the same object, so `observedAt` stays
  anchored to the moment the data was fetched instead of drifting to every
  rebuild, and the stale path has exactly one artifact to serve.
- **`Weather:ReportCacheSeconds` exists as an explicit knob** (0 disables
  the fresh report cache; the last-good entry is still written). It is a
  test seam as much as a tuning option: the stale-serve contract can only be
  observed when the fresh window has expired while the last-good entry
  survives, and no test can wait ten minutes. Design §11's table lists the
  required keys; this (like `Weather:BaseUrl`) is optional tuning with a
  production-sensible default.
- **Last-good serving:** the last SUCCESSFUL report per location is kept
  24h under its own key. On an upstream failure with a fresh-cache miss it
  is returned with its original `observedAt` — the timestamp IS the "as of"
  marker; no separate stale flag was added (design.md §7/§9 did not specify
  one). The 24h ceiling bounds both staleness (a "today" report older than a
  day no longer describes today) and cache growth. Last-good entries are
  never written back into the fresh cache, so recovery is immediate: the
  first request after the upstream recovers rebuilds. The 24 h horizon is
  enforced by the service itself — an age check against the `IClock` at
  serve time (review addition), not only by the entry's TTL — because the
  cache's expiry clock is the real one and cannot be wound forward in tests;
  in production the two horizons coincide.
- **Cache stampede accepted.** There is no per-key lock, so concurrent
  first-calls for the same location each go upstream (NWS returns
  identical payloads; the cache is last-writer-wins with the same content).
  Rationale: traffic is role-gated internal portal use, the duplicate calls
  are bounded by the fresh 10-minute window, and NWS's own breaker counts
  concurrent failures — a lock that serializes first-calls would add failure
  modes (lock contention, queue timeouts) for a problem this traffic is
  unlikely to produce. Revisit with a per-key semaphore if telemetry ever
  shows concurrent first-calls for one location mattering.
- **`IMemoryCache` runs without a size limit.** Entries are small (a point
  doc, an assembled report — a few KiB) and realistic usage is a handful of
  locations per user, so unbounded growth is not a credible risk at portal
  scale. The natural future fix if the location cardinality ever grows is
  `SizeLimit` with a per-entry `Size` on the existing entries — a parameter
  change, not a redesign.
- **Cache writes and report assembly sit OUTSIDE the upstream-failure
  classifier.** The service catches any non-cancellation exception from the
  upstream FETCH region (HTTP calls and payload parsing) as an upstream
  failure — network, status, breaker-open, malformed bodies — but nothing
  that is our own code is inside that try. This was not hypothetical: a zero
  relative-expiration value throws `ArgumentOutOfRangeException` in .NET 8,
  and the first draft (cache writes inside the try) classified that local
  bug as "NWS unavailable" and answered 502. A review pass moved the second
  piece of our code out too: `BuildTodayReport` is report ASSEMBLY, not
  upstream interaction, so a module bug must surface as a 500
  INTERNAL_ERROR, not a fake "NWS unavailable" 502 that stale-serves on top.
  Parsing stays classified on purpose — a feed that parses badly violates
  the UPSTREAM's contract (InvalidOperationException/JsonException from the
  client's parse methods, thrown inside the fetch calls). The assembly half
  is not pinnable by test without contrived fixtures: the Task 8 mapping is
  defensive over well-parsed models (empty feeds, null labels and null PoP
  all degrade gracefully), so no realistic parsed payload makes assembly
  throw — the boundary is enforced structurally (try contains only the
  client calls) and by review.
- **Cancellation contract, implemented:** the service's exception filter
  treats an `OperationCanceledException` as a client disconnect — and lets it
  propagate to `GlobalErrorMiddleware`'s carve-out — when it is bound to the
  request's own abort token OR arrives after that token has fired; every
  other cancellation is the upstream path's linked-token timeout (Task 8
  decision log) and takes the stale/502 path. The second clause matters
  because the per-request timeout lives inside `NwsClient.SendAsync` as a
  LINKED token: when a client disconnects mid-fetch, the surfaced OCE carries
  the linked token, not `HttpContext.RequestAborted`, and only the
  `IsCancellationRequested` check sees the disconnect.
- **Data-payload instants serialize in the meta format.** The envelope
  serializer previously had no `DateTime` converter, so data instants
  (`observedAt`, `hourly[].time`) rendered in System.Text.Json's
  round-trippable form — which drops the fraction entirely when the
  milliseconds are zero. Decision: data payloads now use the SAME invariant
  `yyyy-MM-ddTHH:mm:ss.fffZ` shape as `meta.timestamp` (API-wide
  consistency with the Ashley API standard's fixed timestamp shape),
  implemented as private `DateTime`/`DateTime?` converters in
  `EnvelopeResult.SerializerOptions`, pinned by a unit test on
  `OkEnvelope` and end-to-end by the weather happy-path test (pinned clock
  at 19:45:00.000Z). Kind handling mirrors `EnvelopeMeta.FormatTimestamp`
  (Utc passes through, Local converts, Unspecified is treated as UTC).
- **Geocoder options keys:** `Weather:GeocoderBaseUrl` (default
  `https://geocoding.geo.census.gov`, overridable like `Weather:BaseUrl`)
  and `Weather:GeocoderTimeoutSeconds` (default 5). One retry, NO circuit
  breaker — a search is an interactive fallback, and the breaker's fast-fail
  would add a failure mode nothing consumes.
- **The E2E 401/403 use the production envelope writers.** The test scheme
  has no events, so a challenge or policy failure would otherwise surface as
  the framework's bare 401/403 and the envelope assertions would be
  untestable. `WeatherPortalApiFactory` post-configures
  `AuthenticationOptions.DefaultChallengeScheme` and `DefaultForbidScheme` to
  the JwtBearer scheme, so the real `OnChallenge`/`OnForbidden` writers
  produce both envelopes while authentication still runs under the
  header-driven test scheme. The redirect is what lets the suite pin the
  GROUP-level role policy end to end: both weather routes answer anonymous
  callers with the 401 envelope and non-privileged callers with the 403.
- **The endpoint suite replays the module's fixtures in place.** Rather than
  duplicating the four recorded NWS JSONs, `Portal.Api.Tests` references
  `Portal.Modules.Weather.Tests` and reads its embedded resources through the
  (now `InternalsVisibleTo`-shared) `NwsFixtures` loader — one copy of each
  payload stays canonical. The clock is likewise pinned per factory
  (`TestClock`), because with the real clock the fixture-driven report's
  "today" window (and alert expiry) is a moving target.

## 2026-11-16 - Frontend auth package check and the local design-system CSS (Task 10)

- **`@ashley/auth-react` does not resolve; the documented fallback applies.**
  `npm view @ashley/auth-react version` returned E404 against the configured
  Ashley npm feed (artifactory `ashley-npm`), matching the design doc's
  dependencies/open-items row. Per the plan, the SPA builds the Ashley auth
  surface over `react-oidc-context` (3.3.1) + `oidc-client-ts` (3.5.0) with
  EXACTLY the Ashley names - `AuthProvider` and `useAuth`
  (`src/app/AuthProvider.tsx`), `usePermissions`/`PermissionsProvider`
  (`src/lib/permissions.tsx`) and `PermissionGuard`
  (`src/app/PermissionGuard.tsx`). Call sites use only those names, so a
  later package swap is mechanical: it re-implements the two files'
  internals and nothing else. Config arrives from
  `VITE_OIDC_AUTHORITY`/`VITE_OIDC_CLIENT_ID` (`.env.development` committed,
  no secrets); sign-in is redirect-only (no popup), PKCE S256 comes from
  oidc-client-ts's code-flow default (`disablePKCE` stays false) with
  `response_type: 'code'` pinned explicitly; silent renew reuses the
  `/callback` route; the user store is sessionStorage (session-scoped
  tokens), `automaticSilentRenew` on.
- **The ads-* CSS is a faithful LOCAL implementation of the documented
  design system, not a hand-rolled alternative.** The internal design-system
  package is not available in the feeds this repo can reach, so
  `frontend/src/styles/ads.css` implements the documented classes directly:
  tokens (colors, 4px-based spacing with `--ads-space-1` = 8px, radii,
  shadows) as CSS custom properties; the mobile standard's breakpoints
  (576/768/992/1200/1400, min-width), 44px touch targets, `clamp()` fluid
  type scale and 16px mobile inputs; BEM `ads-` classes per the naming
  conventions and component catalog (button variants/sizes/states, headings,
  text, card, toast, role badge, user profile, combobox, error boundary,
  auth overlay, navbar, container/grid, skeleton). Token-derived colors only
  in the component layer (stylelint in Task 14 enforces it), WCAG-AA-checked
  pairs documented in the file header. Small extensions beyond the listed
  elements, all plain BEM inside existing blocks: `ads-user-profile__meta`
  (stacks name over email), `ads-toast__message`/`__actions` (message +
  Retry row), `ads-skeleton(--text/--circle)` and `ads-visually-hidden`
  (the PermissionGuard's loading state), and `ads-auth-protected` — kept
  because the component catalog's authGuard spec defines it as the
  blur-wrapper block around the overlay, but it is currently UNUSED dead
  CSS: the PermissionGuard replaces protected content instead of blurring
  it, and the SPA must not render restricted UI to blur it anyway. Remove
  it if the blur pattern is never adopted (the standalone overlay covers
  the guard's need).
- **create-vite v9 template differences accepted, with two deliberate
  adjustments.** The template now ships oxlint (kept - `npm run lint`),
  TypeScript ~7.0.2 (native tsc), Vite 8 and React 19.3. Adjustments:
  (1) `strict: true` was re-added to `tsconfig.app.json` - the v9 template
  stopped setting it and the older template default is load-bearing for a
  codebase that leans on null-safety; (2) test files are type-checked by the
  build (they live under `src/`) and import their test APIs explicitly
  rather than relying on `vitest/globals` types in the app tsconfig.
  `@testing-library/dom` was added beyond the planned dev-deps list because
  @testing-library/react v16 declares it a required peer.
- **apiFetch contract decisions.** Base path is `/api`; callers may pass
  either `/v1/...` or `/api/v1/...` (normalized). The bearer token comes
  from a module-level token provider wired by AuthProvider's bridge, so
  `lib/api` stays auth-agnostic. Success unwraps `data` (including explicit
  `data: null`); a 200 without the documented envelope is thrown as
  `API_CONTRACT_VIOLATION` rather than trusted; error responses without an
  envelope (bare proxy pages) fall back to safe per-status messages
  mirroring the backend's wire texts. 401 is NOT auto-retried or redirected
  inside the fetch layer: proactive silent renew makes a wire 401 mean
  "genuinely unauthenticated", and the thrown `AUTH_UNAUTHENTICATED` ApiError
  is handled by PermissionGuard (sign-in prompt) - keeping fetch
  side-effect-free.

## 2026-11-17 - The /me fetch is gated on OIDC readiness (Task 10 spec review)

The spec review caught a real integration defect in the Task 10 scaffold:
`PermissionsProvider` fetched `/v1/me` on bare mount, but react-oidc-context
v3 dispatches INITIALISED only after `getUser()` resolves - always after
React's synchronous mount-effect flush - so every boot for a signed-in user
fired an UNAUTHORIZED /me, cached `AUTH_UNAUTHENTICATED`, and (deps `[nonce]`
only) never refetched: signed-in users would have seen "Sign in required"
forever. Fixed shape:

- `PermissionsProvider` consumes `useAuth()` and dispatches three phases:
  `isLoading` -> loading, NO fetch; resolved-but-unauthenticated -> an
  explicit `unauthenticated` state (new `PermissionsValue` member) with NO
  fetch and NO error, and the module-level /me cache is DROPPED (the next
  sign-in may be a different user); authenticated -> `PermissionsCore`
  mounts and fetches once (cache respected), `reload()` still refetches on
  demand after auth is ready.
- The refetch on unauthenticated->authenticated transitions falls out of
  React remounting `PermissionsCore` (a distinct component type from the
  static phase providers) - no setState-in-effect, and stale cross-session
  data cannot leak. A user-loaded event from a silent renew deliberately
  does NOT refetch (a renewed token carries the same roles).
- The provider's children remount across phase transitions; for the portal
  shell that is desired (no stale UI survives sign-out).
- `PermissionGuard` grew the matching branch: unauthenticated renders the
  sign-in overlay (not an error). The guard's 401 branch remains for the
  mid-session case (failed/pending silent renew) and `lib/api.ts`'s 401
  comment now states those precise semantics instead of claiming a wire 401
  means the session is dead.
- `MeResponse.preferredUsername` corrected to `string | null` (backend
  serializes `string?` - null when the preferred_username claim is absent);
  fixtures and the test probe render a `(no username)` fallback.
- Regression coverage: `permissions.authgate.test.tsx` uses the REAL
  `lib/api` against a stubbed fetch so the actual `Authorization` header is
  observable, and pins: no fetch while auth is loading; exactly ONE
  authorized fetch after it resolves with no cached 401; zero fetches on an
  unauthenticated boot (guard shows the sign-in overlay); sign-out drops
  the cache so a different-user sign-in refetches.

## 2026-11-17 - Portal shell, Home and the Role Admin access rule (Task 11 + review fixes)

- **The frontend screen registry is centralized in `features/registry.ts`,
  not the per-feature-folder exports design §5 sketches.** One typed module
  holds every screen's nav metadata (`key`/`name`/`icon`/`route`/`guard`)
  plus the role badge labels, so the shell's nav, the route guards and the
  Home card presentation all read the same source and a new sub-app is one
  entry. With two screens the per-feature indirection would be pure
  ceremony; revisit the layout if the feature count grows.
- **`role-admin` is a portal-level screen key with NO backend sub-app row**
  - `/me` and `/subapps` can never carry it, and the backend's role
  management authorization (Task 7's `RequireSubAppAdminExtensions`:
  `RequireSubAppAdmin` policy) is portal admin OR effective sub-app admin —
  not "admin of a sub-app named role-admin". The original Task 11 guard
  (`can('role-admin', 'admin')`) therefore locked every sub-app admin out
  of the screen (caught in review). Resolution:
  - `usePermissions()` gained `isAdminOfAny` (`isPortalAdmin ||` any held
    role is `admin`).
  - Registry entries carry a `guard` discriminator instead of a flat
    `minimumPermission`: `{ kind: 'minimum', minimum }` for sub-apps,
    `{ kind: 'adminOfAny' }` for the portal-level screen;
    `canAccessEntry()` evaluates it for the nav filter, and
    `PermissionGuard` takes a discriminated props union (`subAppKey` +
    `minimum` OR `adminOfAny: true`) so the two modes cannot be mixed.
    The backend re-checks everything; this shapes UX only.
  - **Task 13 contract:** the Role Admin screen's sub-app picker must scope
    itself to what the user administers (`myRole === 'admin' ||
    isPortalAdmin` from `/subapps`), never showing every sub-app to a
    non-portal admin.
- **The shell's identity chip shows the STRONGEST role across sub-apps**
  (`strongestRole`, exported from `lib/permissions` so the ordering lives
  next to `ROLE_RANK`); portal admins short-circuit to a "Portal Admin"
  badge. Per-sub-app truth stays on the Home cards, which badge the actual
  role for that app.
- **On phones the shell's user block collapses to avatar + Sign out** —
  name and badge are hidden below 768px by one scoped rule in `ads.css`,
  because brand + full user block + sign-out + hamburger does not fit one
  iPhone row. The badge information remains on the Home cards.
- **When `/me` fails the shell renders the shared `PermissionsErrorOverlay`
  instead of chrome with an empty nav** — an app bar over no links would
  read as "you have no access" when the real state is "we could not check".
  The overlay is the guard's exact surface (401 → sign-in prompt, anything
  else → reload + home), extracted so guard and shell cannot drift.
- **Home's own 401 keeps the error toast + Retry, not the guard's sign-in
  prompt (design §9 divergence, documented).** The shell already renders
  the sign-in overlay for the whole portal when auth resolves
  unauthenticated, so a Home 401 means the token THAT request carried died
  mid-session (lib/api semantics) — a per-screen failure surface with
  retry is the honest response, and the toast reuses the ads-toast error
  pattern. Revisit if the UX review prefers a full sign-in prompt there.
- **The mobile nav menu has no Escape/outside-click close in iteration
  one** — it closes on route change and on re-clicking a link (the active
  link does not change the location). Deliberate disclosure scope; add the
  dismissal patterns when a UX pass touches the shell.

## 2026-11-17 — Weather sub-app UI: new ads-* classes, en-US time formatting and the stale marker (Task 12)

- **Five small `ads-*` additions implement the weather screen's layout glue
  (design.md §8: "no bespoke CSS beyond layout glue")** — all BEM inside
  their own blocks, every value from the token block, no raw hex:
  `ads-weather` (stacked report sections under the location heading),
  `ads-weather-hero` (+`__icon`, `__temp` at `--ads-text-3xl`),
  `ads-weather-stats` (+`__item`, `__label`, `__value` — the high/low/precip
  `dl`), `ads-hourly` (+`__item` — `overflow-x: auto` on phones, an even
  one-row grid from 992px up), and `ads-alert` (+`__severity`, `__body`,
  `__title`, `__description` — the design's "dismissible warning banner",
  which the component catalog has no class for; the severity pill pairs
  `--ads-color-on-primary` on `--ads-color-warning` at ~5.0:1 AA). The
  hourly strip's per-item text uses the generic `ads-text` utilities rather
  than another block's elements.
- **Time formatting is pinned to `en-US` in `features/weather/format.ts`.**
  The NWS-backed sub-app is U.S.-only by domain (the backend answers
  422 `DOMAIN_UNSUPPORTED_LOCATION` for anything else), so the screen's
  time conventions follow the data source rather than the device locale —
  and tests are deterministic regardless of the machine's locale. ICU 72+
  renders hour-12 separators as U+202F; the formatters normalize that to a
  plain space so the visible text is the familiar "3 PM". The instants
  themselves are still rendered in the DEVICE's local zone ("as of" shows
  its own age, design.md §7).
- **No separate "stale" badge, though the plan's Task 12 sketch mentions
  one.** The Task 9 backend decision already resolved this: last-good
  reports are served with their ORIGINAL `observedAt` and no stale flag was
  added to the wire. The "As of …" line on the hero is the staleness marker
  the design §7 describes; a frontend-only badge would have to invent a
  wire field or a heuristic.
- **`AUTH_UNAUTHENTICATED` from a weather fetch takes the error toast +
  Retry, consistent with the Task 11 Home decision** (the shell renders the
  sign-in overlay for a whole-portal unauthenticated state, so a wire 401
  here means the token THAT request carried died mid-session).
- **`useGeolocation` is a promise seam without its own busy state** — it
  resolves `{ status: 'granted' | 'failed', reason }` and never rejects; the
  page's `locating` phase owns the button's loading state. It reads
  `navigator.geolocation` at call time (not module load) so Task 14's
  browser-level Playwright geolocation mock injects cleanly.
- **Route slots are boundary-wrapped at the element level** — the
  ErrorBoundary wraps the PermissionGuard AND the screen, so a crash in
  either cannot take down the shell (design.md §9). The role-admin slot is
  wrapped now (around its placeholder) so Task 13 only swaps the child.
- **A geolocation denial, unavailability, timeout or a no-API browser all
  land in the same search fallback** with a short per-reason note
  (`SEARCH_NOTES`), and a 422 `DOMAIN_UNSUPPORTED_LOCATION` reuses the
  search phase with the server's safe message as the note — search is
  never a dead end.

## 2026-11-17 - Weather UI review fixes (Task 12)

Corrections to the Task 12 entry above, plus choices locked in review:

- **Correction: the Task 12 entry overstated "every value from the token
  block".** The weather CSS additions contain no raw colors or shadows, but
  raw LAYOUT lengths do exist as deliberate glue: the 4rem hero icon box,
  the 4.5rem minimum hourly column, and the 0.125rem/0.5rem severity-pill
  padding. The token-only rule holds for colors/shadows; Task 14's stylelint
  should scope "no raw values" to colors accordingly.
- **The desktop hourly strip stays scrollable (`overflow-x: auto`, not
  `visible`).** The original 992px rule turned the overflow off, but the
  backend can serve up to 24 hourly periods (a post-midnight fetch), and a
  ~1900px strip painted past the container gives the PAGE a horizontal
  scrollbar. The grid keeps its even one-row shape when the periods fit and
  scrolls only when they must - design.md 8's "horizontally scrollable
  hourly strip" now holds at every width.
- **The error toast grows a secondary escape: "Search for a different
  location"** - `search` phase with NO notice, keeping the primary
  Retry-same-coords action. An upstream failure should not trap the user
  in a retry loop against a location they may want to abandon; the escape
  is the same fallback every other failure path lands on.
- **ErrorBoundary Retry remounts the slot at its INITIAL state and
  deliberately does NOT auto-refetch.** A retried WeatherPage mounts at
  `idle` - no geolocation prompt (it only ever fires on explicit user
  action, design.md 7) and no report fetch. Auto-refetching on retry would
  build a crash loop (crash -> refetch -> crash) whenever the crash is
  caused by report content; Task 13 must not "fix" Retry into a refetch
  either - the no-op IS the loop avoidance.
- **`useGeolocation` passes `{ timeout: 10000, maximumAge: 300000 }`.** The
  10s timeout routes a hanging position into the already-implemented
  timeout-to-search fallback instead of leaving the button in its loading
  state forever; the 5-minute maximumAge accepts a cached fix because a
  weather screen does not need sub-minute location freshness, and asking
  the OS for a fresh fix costs the user waiting.
- **The alert `severity` doc now states the real vocabulary.** The field is
  the NWS feed's CAP severity (`properties.severity`) passed through
  verbatim - "Extreme"/"Severe"/"Moderate"/"Minor"/"Unknown", empty string
  when the feed omits it - NOT the event names ("Watch"/"Warning") the
  first draft's comment suggested. Test fixtures aligned to the real
  vocabulary; `title` remains the event name.
- **A dead NWS icon URL hides itself instead of painting a broken-image
  artifact** (`onError` -> local state, keyed by `src` so a NEW icon URL
  remounts fresh while a previously failed URL stays hidden); the condition
  text still carries the meaning.

## 2026-11-17 - Role Admin screen: picker scoping, optimistic mutations, DELETE-only revocation (Task 13)

The iteration-one UI's last screen. Where it diverges from, or locks in,
the plan's sketch:

- **The picker's scoping reads the `/subapps` RESPONSE, not the `/me`
  context.** An option appears when `myRole === 'admin'` OR the response's
  own `isPortalAdmin` is true (a portal admin may administer every enabled
  sub-app, including ones where their `myRole` is null/viewer - their badge
  there reads "Portal Admin", the same presentation rule as Home's cards).
  The route guard (`adminOfAny`) guarantees a non-portal admin arrives
  holding at least one 'admin' role; the empty-picker card is purely
  defensive (e.g. a portal admin when NO sub-app is enabled, or a
  mid-session revocation the guard has not caught up with). Selection is
  local state with a DERIVED default (the first option when the picked key
  is absent from a refreshed options list), not a URL param - the screen is
  one picker + one list deep, and a URL contract would buy nothing.
- **Revocation is the two-step inline confirm, Escape-reset.** First click
  arms (accessible name becomes "Confirm revoke <sub>", `aria-pressed`
  announces the armed state); the second click fires DELETE. The pinned
  reset rule is ESCAPE on the armed button (focus is already there after
  the click) - no blur and no timeout, which would fight a user
  mid-decision or linger armed indefinitely. One row is armed at a time
  (single `confirmUserSub` in the page), and any roles reload drops it.
  The revoke button is a default-size `ads-btn--danger` (44px), NOT `--sm`
  (36px) - the 44px target rule outranks the denser look on mobile.
- **DELETE only.** The recorded Task 7 contract killed PUT-null; the
  screen never sends a null role. Revoke is optimistic (row gone on the
  confirm click) and success does no reconciliation - idempotent DELETE,
  envelope `data: null`.
- **Optimistic grant settles on the server's returned row.** The PUT's
  response replaces the optimistic entry because the server is
  authoritative (a concurrent admin's write can win the race); the test
  pins this by having the mock return a DIFFERENT role than was sent. An
  already-listed userSub updates its row in place (the PUT upserts; the UI
  must not duplicate). Client validation (blank; > 64 chars, mirroring the
  server's rule) short-circuits with an inline error and never hits the
  network. The input clears only on a settled grant; the role radio keeps
  the admin's last choice.
- **Mutations carry a fetch-generation guard, not just a seq guard.** The
  roles list fetch is seq-guarded like WeatherPage's. A mutation captures
  that seq at start and writes state at settle ONLY if no newer roles load
  began - a sub-app switch or Retry during an in-flight grant must not be
  clobbered by the mutation's optimistic/settled list (the toast still
  reports the outcome either way). Mutations also serialize on a
  `mutationPending` flag (grant + every revoke button disable), which is
  simpler and honest: one role change in flight at a time.
- **One toast, per-status action, cleared on the next activity.** 403 ->
  server message + "Back to home" (permissions changed mid-session; every
  further call fails the same way). 404 -> server message + an AUTOMATIC
  picker re-fetch (the screen's picker is stale relative to the registry),
  plus a manual "Refresh sub-apps" button; the auto re-fetch is bounded to
  ONCE per key (`lastNotFoundKey`, cleared by the next successful roles
  load) because if the rebuilt picker still lists the 404ing key - a
  registry inconsistency the real backend cannot produce, both endpoints
  read the same registry - refetching on every failure would spin forever.
  Anything else (network/500/401) -> server message + Retry, which
  re-fetches the roles list. The dismissal rule pinned in tests: ANY new
  activity (a roles load or a mutation starting) clears the toast; it
  never auto-expires.
- **`userSub` is rendered as a monospace `<code>` that WRAPS
  (`overflow-wrap: anywhere`), not an ellipsis.** An admin revoking by
  identifier must be able to read all of it; ellipsis would hide the very
  characters that distinguish two grants. The grant form's label is
  "User ID (Keycloak sub claim)" and its helper text spells out the WHY
  (a username would create a grant that never matches the target's token)
  - the recorded contract made this the one thing the screen must not
  leave ambiguous.
- **CSS additions: one `ads-role-admin` block (layout glue only).**
  `__picker`/`__picker-option` (+`--selected`: primary-soft surface +
  primary border, chosen over inventing a selected-button variant),
  `__roles`/`__role-row`/`__user-sub` (monospace + wrap), `__form`/
  `__field`/`__label`, and `__role-options`/`__legend`/`__role-option`
  (fieldset reset, 44px labels, `accent-color` from the primary token).
  One REUSE worth noting: the grant input takes `ads-combobox__input`
  because the local ads.css ships no generic text-input block - that class
  IS the text-input style (44px target, 16px mobile font); renaming it is
  a Task 14 cleanup candidate, not a new class.
- **ErrorBoundary Retry still remounts at the initial state.** The page's
  mount fetch (picker) is initial data loading like Home's, not the
  forbidden auto-refetch: the boundary's Retry re-mounts a fresh screen,
  and nothing anywhere retries a failed fetch WITHOUT user action (every
  Retry lives on a toast the user clicks).
- **Test-stability note for the two-stage fetch:** the roles fetch fires
  from an effect that depends on the picker's completion, so tests must
  await the roles stage (skeleton/empty-note/row) before asserting on it -
  a test that stops observing between the two stages can let the effect
  flush after afterEach's mockReset (observed as an intermittent
  unimplemented-mock TypeError). The suite ran 10 consecutive clean passes
  after pinning that.

## 2026-11-17 - Role Admin review fixes: concurrency tests, GrantForm rename, mono token (Task 13)

Corrections from the Task 13 code review. Choices locked here:

- **The switch-during-in-flight-mutation race is now PINNED by a test** (the
  WeatherPage controlled-promise pattern): a grant left hanging while the
  admin switches sub-apps; the reports list lands, THEN the grant settles.
  The seq-generation guard must skip the settlement - no ghost row in the
  new sub-app's list, the new view untouched, and the busy state released
  (the grant DID succeed server-side; it just never paints on the screen
  the admin has left). Alongside it, the roles state now CARRIES the key
  it was loaded for and the render derives the skeleton whenever that key
  differs from the current selection - fixing the one-frame transient
  where the old list painted under the new heading between the picker
  click and the roles load's own loading flip. Pure-render derivation, no
  new setState, no change to the flake-fixed await pattern.
- **Mutation serialization is pinned twice.** While a grant is in flight
  the grant button AND every revoke button disable (one role change in
  flight at a time; a second click cannot fire a second PUT). The
  Enter-key implicit-submission path is covered by two belts: the
  disabled default button blocks the browser's implicit submit (jsdom
  enforces this), and GrantForm's own `busy` short-circuit now returns
  before validation for ANY submit event that reaches the form -
  `fireEvent.submit` pins the backstop.
- **The decision-log claim "ANY new activity clears the toast" is now
  actually pinned**: a new test starts a second grant while the first
  attempt's failure toast is up and asserts the toast is gone BEFORE the
  second PUT settles. (The original Task 13 entry's sentence stood ahead
  of its evidence - this closes that gap the preferred way, with the test.)
- **`UserPicker.tsx` renamed to `GrantForm.tsx`** (component `GrantForm`).
  It grants a role to an identifier; it picks nothing - and the screen
  already HAS a picker (the sub-app selector). Code and this log now
  agree; the CSS block stays `ads-role-admin__*` (the form's classes were
  never picker-named).
- **Appended-grant ordering trade-off, recorded:** a grant to a NEW
  userSub appends the row at the END of the current list and stays there
  until the next roles refetch, even though the server would sort it
  (role desc, then userSub ordinal) into a different position; an
  in-place role change keeps the row's position for the same reason.
  Deliberate: re-sorting locally would silently invent a second ordering
  opinion that could drift from the wire contract, and a refetch after
  every grant is exactly the chatty behavior the optimistic update exists
  to avoid. The next navigation/refetch restores the served order.
- **The monospace stack is now the `--ads-font-mono` token** (Typography
  section of ads.css: ui-monospace, Cascadia Mono, Consolas, Courier New).
  The role-row's user-sub consumes the token instead of the raw stack it
  shipped with; the token is the Task 13 review's tokenization candidate,
  done now since it was trivial. No brand mono font is bundled - this is
  the system stack by design.
- **Stale `/me` after self-mutations is accepted for iteration one
  (Task 14 note):** revoking or downgrading YOUR OWN role on a sub-app
  does not call `permissions.reload()`, so the shell's nav/badges can show
  a role you no longer hold until the next reload. The backend re-checks
  every call (the next API call fails 403 and the guard surfaces it), and
  the seed-admin path recovers, so this is a UX staleness issue, not an
  authorization one. A follow-up should decide whether a self-affecting
  mutation triggers `reload()` (and whether the whole-portal refetch
  blinks the shell) - deliberately NOT improvised here.
- **Test-count arithmetic:** the review estimated ~146-150; four tests
  were specified (switch-race, serialization, implicit-submit,
  toast-clearance) and four were added - 140 + 4 = 144 is the correct
  count for this scope, not a shortfall.

## 2026-11-17 - CI pipeline: gate design, coverage enforcement and deferrals (Task 15)

- **`-warnaserror` is ENFORCED, now, while the build is still at zero
  warnings.** Verified locally first: `dotnet build -c Release -warnaserror`
  on the whole solution produces 0 warnings / 0 errors. Adopting it at zero
  is the only moment it is free - after the first warning lands, adopting
  it means fixing that warning under deadline. New warnings fail the PR
  from today.
- **coverlet.msbuild threshold args do NOT apply to this repo's collector,
  and the collector cannot express the standard's floors.** The test
  projects reference `coverlet.collector` (not `coverlet.msbuild`);
  `/p:Threshold=...`-style properties are silently ignored by
  `--collect:"XPlat Code Coverage"` - a false-pass trap. The collector's
  runsettings path can enforce thresholds, but coverlet supports exactly
  ONE threshold value applied to every listed `ThresholdType`
  (`line,branch,method` - there are no `statement`/`function` values in
  coverlet; the standard's words map to line/method), and it evaluates
  that threshold PER TEST-HOST RUN. Per-run totals are structurally wrong
  for this repo: Portal.Api.Tests transitively loads all three production
  assemblies (its run total was 74% lines pre-exclusions), while
  Weather.Tests loads Core with zero coverage (60%). Decision: the
  collector only COLLECTS (cobertura per project); a new
  `scripts/check-coverage.ps1` unions the per-project reports at
  line/branch/method granularity and enforces the floors ONCE, repo-wide:
  statements/lines 80%, branches 75%, functions 80% (design.md §10). The
  mapping statement-vs-line and function-vs-method is coverlet's line and
  method metric - cobertura/coverlet have no separate statement count.
  The gate was verified in BOTH directions locally (passes at the real
  numbers; fails with exit 1 at artificially raised floors).
- **Backend exclusions (coverlet `<Exclude>`, documented, not gamed):**
  EF-generated migrations (`Portal.Core.Migrations*` - Initial, Designer,
  model snapshot; 270 lines that only ever execute against a real
  database - exercised by the Docker-gated pass, no unit suite can reach
  them) and the EF design-time factory (`PortalDbContextFactory` - dotnet
  ef IDE glue, never an application code path). Everything else stays IN.
  Result: statements/lines 97.1% (1139/1173), branches 85.9% (304/354),
  functions 95.5% (275/288) - well above the floors. Note: coverlet
  runsettings `<Exclude>` filters are COMMA-separated; the first draft
  used spaces and silently excluded NOTHING (the union then fell to
  59.4% - which is how the bug was caught, not hidden).
- **Frontend coverage measures ALL app source, with two new tests added
  rather than exclusions.** `coverage.include: ['src/**/*.{ts,tsx}']`
  makes untested entry points show their real 0% instead of silently
  disappearing. That surfaced `lib/oidc.ts` at 0% and `AuthProvider.tsx`
  at 0% (mocked in every prior test); new `lib/oidc.test.ts` (env guard
  throw branch + PKCE/response_type/silent-renew invariants over the REAL
  UserManager) and `app/__tests__/App.test.tsx` (the REAL AuthProvider
  stack mounted under MemoryRouter: first-visit boot renders the sign-in
  overlay and fires NO API call, pinning the Task 10 contract; useAuth
  wrapper over the real OIDC context) close them to 100% and 62.5%
  respectively. The only file EXCLUDED is `main.tsx` - the createRoot
  bootstrap (mount DOM, no logic; untestable in unit tests by design).
  Test infrastructure (`*.test.*`, `src/test/`) and `vite-env.d.ts` are
  excluded as non-app code. Thresholds 80/75/80/80 live in
  `vite.config.ts` `coverage.thresholds`; a violation exits non-zero
  (verified locally at artificially raised floors). Current numbers:
  statements 94.85%, branches 89.26%, functions 94.7%, lines 96.56%.
- **v8-vs-istanbul red herring, recorded so nobody re-chases it.** With
  `all: true`-era configs the coverage table appeared to DROP files
  (routes.tsx, useGeolocation.ts, WeatherReport.tsx, GrantForm.tsx,
  format.ts, the mocked api modules). Both providers produced identical
  totals after a cache purge; diffing the JSON against the table showed
  the "missing" files are 100%-everywhere and the text reporter HIDES
  fully-covered rows (skipFull). The data was never lost. Istanbul was
  installed as a suspected fix and removed again; `@vitest/coverage-v8`
  (5.1.0, matching vitest exactly) is the dependency.
- **Deferred to Task 14 (why the CI file does not reference them):**
  the e2e job BODY (Playwright + docker compose stack - Playwright is not
  installed; the committed skeleton is manual-dispatch-only and its
  placeholder step FAILS ON PURPOSE so a manual run cannot green an empty
  suite), stylelint, jest-axe/axe accessibility scans and Lighthouse CI -
  none of these tools exist in the repo yet, and a workflow step that
  invokes tooling that is not installed is a lying green. The design doc's
  "accessibility on every PR" gate lands with Task 14's non-Docker
  portion, as planned.
- **Action pins are the current stable majors (verified against GitHub
  releases on 2026-11-17):** `actions/checkout@v7` (7.0.1),
  `actions/setup-dotnet@v6` (6.1.0), `actions/setup-node@v7` (7.1.0),
  `actions/upload-artifact@v7` (7.0.2). The task's `@v4` example predates
  the current majors; major-version tags receive non-breaking updates,
  so pinning the newest major is both current and low-maintenance.
  `setup-node@v7` carries `cache: npm` (lockfile-aware). NuGet caching is
  deliberately NOT configured - `setup-dotnet` cache requires
  packages.lock.json files the repo does not produce; restore cost does
  not justify introducing lock-file churn in this task.
- **Node 24** (`node-version: 24`) matches the local development runtime
  (v24.22.1); the workflow is the spec for the runner, so the two stay
  aligned by choice, not by accident.
- **Blocking is a repository setting, not a YAML property.** Every job
  that must gate a merge runs on `pull_request` (backend, frontend);
  once the repo is pushed to GitHub, branch protection must mark
  `backend` and `frontend` as required status checks for the
  "block merge on failure" clause of design §10 to be real. The repo is
  local-only at the time of writing; the workflow is written to be
  correct when pushed and could not be live-run.
- **Triggers/concurrency:** `push` + `pull_request` on `master` (the
  repo's default branch) plus `workflow_dispatch` (needed by the e2e
  skeleton; also useful for full manual runs). `concurrency` cancels
  superseded runs of the same ref (per-PR head ref). Permissions are
  minimal (`contents: read`). No NuGet/node artifact caching beyond
  setup-node's npm cache. The dist upload from the build was skipped
  (optional per the task): build success is the gate; dist is not
  consumed anywhere yet.
- **Critical-code 95% targets: reported every run, not yet gated.** The
  checker prints per-class numbers for `Portal.Core.Permissions.RoleResolver*`
  and `Portal.Api.Auth.*`: RoleResolver, SeedAdminMatcher, the auth
  envelope events and the requirement/attribute/extensions classes are at
  100% lines+branches; `SubAppRoleHandler` sits at 92.9% lines / 85.7%
  branches (two route-value fallback cases unexercised) and
  `SubAppAdminRequirement` at 88.9% lines. Gating 95% today would red
  every PR; the honest sequence is: close those specific branch cases in
  the auth test scope, THEN add the 95% gate to the checker for exactly
  those patterns. Recorded here so the gap is a tracked follow-up, not a
  silent acceptance.

## 2026-11-17 - CI review fixes: npm registry auth, checker exit codes (Task 15)

Corrections from the Task 15 code review:

- **npm registry auth is now wired for the CI frontend job — the org feed
  is auth-required.** Every `resolved` URL in `frontend/package-lock.json`
  points at `ashleyfurniture.jfrog.io/artifactory/api/npm/ashley-npm/`
  (verified: that is the only registry host in the lockfile), and an
  anonymous request to that feed 401s. `actions/setup-node@v7` now runs
  with `registry-url: 'https://ashleyfurniture.jfrog.io/artifactory/api/npm/ashley-npm/'`
  — setup-node writes an `_authToken` entry for that registry into the
  runner's `~/.npmrc` — and the `npm ci` step carries
  `NODE_AUTH_TOKEN: ${{ secrets.ARTIFACTORY_NPM_TOKEN }}`. PREREQUISITE
  (ops, owned by whoever pushes this repo to GitHub): `ARTIFACTORY_NPM_TOKEN`
  — an Artifactory identity token with npm read scope — must be configured
  as a repository secret BEFORE the first CI run; without it every package
  install 401s and the frontend job fails. Switching the lockfile to public
  npmjs.org was REJECTED: the org feed is the supply-chain policy, and the
  local development `~/.npmrc` already resolves everything through it.
- **A committed `frontend/.npmrc` was considered and deliberately SKIPPED.**
  The development `~/.npmrc` already pins
  `registry=https://ashleyfurniture.jfrog.io/artifactory/api/npm/ashley-npm/`
  globally (with the token — tokens NEVER go in committed files), and
  `npm ci` fetches tarballs from the lockfile's resolved URLs regardless of
  any `registry` setting, so a project `.npmrc` would add nothing locally
  while risking devs whose user-level config authenticates by a different
  mechanism (an unscoped `_auth`, a different virtual-repo path, a mirror):
  a project-level `registry=` overrides their user-level setting and their
  auth may not follow the new URL. CI is covered by setup-node's
  `registry-url` instead; `npm ci` re-verified working locally after the
  decision. This entry is the record of that choice.
- **`check-coverage.ps1`'s exit-2 path was dead code — fixed.** The script
  sets `$ErrorActionPreference = 'Stop'`, under which `Write-Error`
  terminates (empirically exit 1) BEFORE `exit 2` ran, so the intended
  contract — 0 pass / 1 gate failed / 2 misconfiguration — could never
  produce a 2 for "no reports". The no-reports `Write-Error` now carries
  `-ErrorAction Continue` (an explicit per-cmdlet override beats the
  preference variable), the message is still written, and control reaches
  `exit 2`. All three exit codes re-verified locally (PASS at the real
  numbers, exit 1 at raised floors, exit 2 with an empty reports path).
- **The checker now resolves a relative `-ReportsPath` against the repo
  root** (`Split-Path -Parent $PSScriptRoot`), not the caller's working
  directory, so `pwsh scripts/check-coverage.ps1 -ReportsPath backend/TestResults`
  behaves identically from any cwd — a run started from `backend/` used to
  look for `backend/backend/TestResults`. Absolute paths pass through
  unchanged; documented in the script's `.PARAMETER ReportsPath`.
- **`backend/coverage.runsettings` lost its dead `<ThresholdType>` /
  `<ThresholdStat>` nodes.** With no `<Threshold>` value set they were a
  no-op (coverlet's default threshold is 0), and the file header already
  states thresholds are enforced by `scripts/check-coverage.ps1`.
- **`vite.config.ts`'s coverage comment cited a nonexistent
  `routes.test.tsx`;** the App→routes composition is covered by
  `app/__tests__/App.test.tsx` (alongside `lib/oidc.test.ts`). Comment only.
- **`vitest` is pinned EXACT (`5.1.0`)** to match `@vitest/coverage-v8`'s
  existing exact pin — a floating vitest beside a pinned coverage provider
  is the provider-version-mismatch trap on the next dependency refresh;
  lockfile synced and the suite re-run (148/148).
- **`npm run lint` (oxlint) joined the frontend CI job** between install
  and the coverage run — oxlint exists locally and passes; the job's step
  list now matches what the repo actually runs.
- **Known follow-up: .NET 8 is past EOL (2026-11-10).** The design doc
  pinned .NET 8, so the pipeline targeting 8.0.x remains deliberate; the
  net8→net10 move (SDK, EF provider, any API delta) is a question for the
  NEXT ci.yml touch — deliberately NOT migrated in this task.

## 2026-11-17 - README written pre-Docker (Task 16)

The README runbook was written and verified on a workstation with **no Docker
installed**. Consequences, so a reader knows exactly what "verified" means:

- Every non-Docker command in the README was executed as written and passed:
  `dotnet test backend/GTS.Portal.sln` (164: 33 Weather + 24 Core + 107 Api),
  the Release `-warnaserror` build (0 warnings), the coverage gate
  (97.1/85.9/95.5), and on the frontend `npm install`, `npm run lint`,
  `npm test -- --run` (148), `npm run test -- --coverage`
  (94.85/89.26/94.7/96.56) and `npm run build`. The backend was booted for
  real without Postgres or Keycloak: the registry-seed error is logged and
  the host still answers `/api/v1/subapps` with the 401 envelope, and the
  Vite dev server's `/api` proxy returns the same envelope through :5173.
- The Docker-gated steps (compose stack, `dotnet ef database update`, E2E)
  are documented as they will be run and explicitly marked pending.
  `dotnet ef database update` was executed only to its first connection
  failure (`Failed to connect to 127.0.0.1:5432`) — that verifies the
  command shape and the startup-project connection string, NOT migration
  application, which remains unconfirmed until the Docker pass.
- Runbook-relevant discovery: the `dotnet-ef` local tool manifest lives at
  `backend/.config/dotnet-tools.json`, so `dotnet tool restore` run from the
  repo root fails with "Cannot find a manifest file". The README documents
  the `backend/`-rooted invocation (`cd backend` first; `--project
  src/Portal.Core --startup-project src/Portal.Api` paths relative to
  `backend/`).

## 2026-11-17 - Final review dispositions (iteration 1)

Five items from the final review — dispositions, not changes. Each records
where the implementation stands apart from design §3/§7/§9 or extends a
recorded decision, so the divergence stays a decision rather than drift.

- **Rate limiting (MEDIUM) is DEFERRED to the P6M gateway (APISIX) — the
  design's own placement.** Design §7 and the API standard both call for
  leaky-bucket rate limiting (100 req/min/user); the design explicitly places
  it "at the gateway", and the local iteration-one build has no gateway in
  front of it, so the app itself enforces none. The API standard's rate-limit
  response headers (`X-RateLimit-*`, `Retry-After`) are likewise a gateway
  concern. CONDITION: if the portal is ever deployed without a gateway in
  front of it, `AddRateLimiter` with the standard's leaky-bucket defaults
  must land in `Portal.Api` BEFORE that deployment.
- **`API_INVALID_REQUEST` is specified but unused.** Design §9's error-code
  list names it; the implementation emits `VALIDATION_ERROR` for both
  bad-input call sites (weather coordinates, role-grant body). One code,
  one meaning; split only if a future endpoint must distinguish
  schema-mismatch from value-validation.
- **504 is specified but unused.** Design §9 says "upstream failures as
  502/504"; the implementation maps ALL upstream failures (NWS timeouts
  included) to 502 `UPSTREAM_UNAVAILABLE`. Deliberate: one upstream-outage
  shape keeps the stale-serve semantics and client handling simple; revisit
  only if an operator needs to distinguish timeouts from hard failures.
- **405 extends the plain-404 decision rather than adding a new one.** The
  Task 5 decision (unmatched routes keep the framework's bare 404) does not
  literally cover 405 — method mismatch on a matched path — which is
  likewise a bare framework response today and is never triggered by the
  SPA. If framework responses are ever wrapped in the envelope, the same
  deliberate change covers both statuses.
- **`Ashley.Authentication` (design §3 dependency row) is dispositioned: NOT
  available in the public NuGet feed this build restores from.** The
  workstation's only configured NuGet source is nuget.org, and the package
  is absent from it — verified 2026-11-17 against nuget.org's flat-container
  API (404 for the ID) and search API (0 hits); `dotnet package search`
  itself could not run here (no .NET SDK on PATH), so the web check the
  review allowed stands in for it. Same posture as the npm-side
  `@ashley/auth-react` E404 (Task 10). The implementation uses standard
  `Microsoft.AspNetCore.Authentication.JwtBearer` plus the repo's own
  authorization handler implementing the Ashley auth patterns
  (`RequireSubAppRole`/`RequireSubAppAdmin`); if an internal feed carrying
  `Ashley.Authentication` is ever reachable, swapping the bearer wiring onto
  it is mechanical and desirable for standards conformance - follow-up
  recorded for that moment.

## 2026-11-18 — Local infrastructure: live-verified stack and review fixes (Task 2)

Task 2's compose stack (`docker-compose.yml`) and dev realm
(`keycloak/import/gts-portal-dev-realm.json`) are live on this workstation
and verified end to end on 2026-11-18: both services up (db healthy), the
realm imports at container start, OIDC discovery answers 200, a direct-grant
token carries `aud: gts-portal` with `sub`/`preferred_username` intact,
`dotnet ef database update` applies the migrations against the real
container, and the API round-trips a real JWT through `/me` (200). The
choices and the review fixes, recorded:

- **(a) The Keycloak image is pinned to the 26.x patch `26.8.2`, not the
  plan's floating `26.0`.** The plan's tag freezes a historical build while
  26.x keeps moving; pinning the newest patch at authoring time (pulled and
  verified 2026-11-18) means the dev realm's import semantics and the token
  shape cannot drift under us between checkouts. Image bumps are deliberate
  edits to this file, not silent pulls.
- **(b) The plan's `.env` file was intentionally never created.** The plan
  listed a gitignored `.env` of dev-only values; the compose file instead
  inlines those values (Postgres credentials, bootstrap admin), exactly as
  the plan's own compose sketch does, and nothing references `.env` - so the
  file would have been a second copy of the same dev-only constants to keep
  in sync, for zero benefit. Revisit only if a non-inline value appears.
- **(c) `directAccessGrantsEnabled: true` is a deliberate dev-only
  convenience, not an oversight.** It lets scripted verification mint a
  token with one POST (no browser, no PKCE round-trip) - the same call that
  verified the audience mapper and the API round-trip. It weakens the OIDC
  posture (ROPC sidesteps the redirect flow) and MUST NOT reach any
  non-local realm: the production posture is Keycloak `start` mode with real
  configuration behind TLS - the authentication standard forbids HTTP
  authentication endpoints - and this realm answers only on
  `localhost:8080`. The `-dev` realm name is the firewall between the two
  postures; a realm import without the flag is the only acceptable shape
  anywhere else.
- **(d) `defaultClientScopes` extends the plan's `profile,email` with
  `web-origins`, `basic` and `acr`.** Rationale: Keycloak's `basic` scope
  carries the `sub` and `sid` protocol mappers - without it the access token
  loses the claims the app keys on (`sub`/`preferred_username` matching in
  `SubAppRoleHandler`, DB role lookup by `sub`) and session correlation
  loses `sid`; `acr` supplies the `acr` claim; `web-origins` populates the
  `allowed-origins` claim backing the SPA's CORS posture. All verified
  present in the minted token.
- **(e) `realm_access` is intentionally ABSENT from tokens.** The `roles`
  client scope is deliberately NOT in `defaultClientScopes`, so no token
  carries realm roles - the app resolves roles from its own database plus
  `Portal:SeedAdmins` (Task 6 decision), and a role copy inside the JWT
  would be a second source of truth to keep honest. The realm-level
  `portal-admin` role exists for console visibility only (kept on import;
  its JSON description now says exactly that, replacing a wording that
  overstated the role as "belt-and-braces"). Verified: the minted token
  carries no `realm_access` claim.
- **(f) `fullScopeAllowed: false` on the client (review fix).** The default
  `true` fired Keycloak's deprecation warning on every token request
  (`TokenEndpoint.full-scope-allowed`) and granted the client the full realm
  role scope it does not use. `false` scopes the client's token claims to
  its own mappers/scopes - it needs only `sub`, `preferred_username` and
  `aud`, all still present post-change - and the warning is gone from the
  logs on a fresh token issuance.
- **(g) `restart: unless-stopped` on both services and
  `stop_grace_period: 30s` on keycloak (review fix).** unless-stopped
  auto-recovers the stack after a host reboot (the engine restarts the
  containers it finds running) - this stack IS the local dev environment, so
  a reboot should not demand a manual `docker compose up -d`. The "unless"
  clause is the escape: an explicit `docker compose down` still stops it
  durably. The 30s grace period exists because Quarkus's shutdown exceeds
  compose's 10s default and the default SIGKILL lands mid-shutdown against
  the in-container H2 dev store - repeated kills can corrupt that store
  (a corrupted one heals only by container recreation, since keycloak has no
  volume; the grace period keeps routine stops clean instead).
- **(h) The IGNORE_EXISTING re-import trap, documented in the README.** The
  import strategy is `IGNORE_EXISTING`: a realm that already exists in the
  running store is never overwritten on restart, so edits to the import JSON
  silently do nothing to a live stack. The remedy is container recreation
  (`docker compose up -d --force-recreate keycloak`) - the dev realm's store
  is container-local (no keycloak volume), so a fresh container always boots
  from the import file. This session applied the (f) change exactly that way
  and verified it twice: the log line `Realm 'gts-portal-dev' imported` after
  recreation, and `fullScopeAllowed: false` read back through the admin API.
  Anyone changing the realm must follow the same path.

## 2026-11-18 - Auto-migrate at startup and the real-Postgres confirmation pass (deferred Task 7 risks)

The pass the Task 7 entry reserved for the Docker window: wire `Migrate()`
ahead of the seed, and confirm on a real server what EF InMemory structurally
cannot prove. Executed against Testcontainers Postgres 16-alpine
(`RealPostgresConfirmationTests`, `[Trait("RequiresDocker","true")]`: one
container per test class on a random host port, one FRESH database per test
via `CREATE DATABASE` over the admin connection, the compose dev stack never
touched). Docker was up on this workstation (Rancher Desktop); the runbook's
`down -v` drill was NOT executed against the dev stack itself because that
stack was declared off-limits for this pass - the mechanism is proven
per-fresh-database by the container suite and against the live dev database
by an observed idempotent boot (below).

- **`RegistrySeedHostedService` now migrates before seeding.** The hosted
  service applies `Database.MigrateAsync` ahead of `DbInitializer.SeedAsync`
  in the same DI scope, so `docker compose down -v && docker compose up -d &&
  dotnet run` is a zero-command database bootstrap: migrations auto-apply,
  then the insert-if-missing seed re-applies. `dotnet ef database update`
  stays the documented manual alternative; the README's startup/no-longer-
  manual-migration wording was updated to match. Live-verified against the
  dev stack (already migrated): the boot logs "Database migrations applied."
  then "Sub-app registry seed applied." and serves.
- **Migrate failure and seed failure log DISTINCTLY, same tolerance.** Each
  stage owns its catch: "Database migration failed; the schema may be missing
  or stale" versus the existing "Sub-app registry seeding failed; the
  registry may be empty or stale" - an operator must be able to tell schema
  trouble from registry trouble without reading stack traces. Both continue
  startup (the seeder's original posture; a migration failure does NOT crash
  the host in dev). On an unreachable database the migrate stage fails
  FIRST, the seed stage fails after it, and the host still boots and answers
  the 401 challenge - `SeederFailureToleranceTests` proves exactly that with
  unchanged assertions, now exercising BOTH tolerance paths. No separate
  migrate-failure test was added: that same test would fail loudly
  (`CreateClient` throws) if the migrate failure ever propagated, so it pins
  the new wiring as-is.
- **Non-relational providers skip the migrate stage**
  (`db.Database.IsRelational()`). The test factories swap the DbContext to
  EF InMemory, which has no migrations - an unconditional `MigrateAsync`
  would throw inside host start on every authenticated test host. Their
  pinned behavior is untouched (the whole 164-test non-Docker suite passed
  unchanged).
- **Production posture (P6M):** app-side migrate-on-start is the
  iteration-one choice, matching the design's single-replica local shape.
  If the portal ever runs more than one replica against one database,
  concurrent first-boot migrations could race through the history table;
  the documented alternative is init-container migrations or a one-shot
  migration job. Recorded as an option, deliberately not implemented.
- **Confirmation results** (all five tests green against real containers):
  - *Auto-migrate + seed*: a fresh database ends host start with exactly
    `20261116130139_Initial` applied, the registry row present exactly
    once, and empty `user_sub_app_roles`/`audit_log` tables.
  - *Unique index enforced*: a second `SaveChangesAsync` on a duplicate
    `(user_sub, sub_application_id)` throws `DbUpdateException` wrapping
    `PostgresException` with SqlState 23505 (UNIQUE - not the FK, which
    both rows satisfy). InMemory enforces no indexes; this is the proof it
    could never give.
  - *timestamptz round-trip*: an `AuditLogEntry` written Kind=Utc with
    123ms fraction and one written Kind=Local with 456ms both read back
    tick-exact and Kind=Utc through a fresh context. The Local row is the
    sharper proof: Npgsql rejects Kind=Local for `timestamp with time
    zone` outright, so the row reaching the database at all IS the
    `NormalizeOnWrite` conversion evidence, and the Utc-kind read back is
    `MarkUtcOnRead`. Millisecond precision is chosen because the column's
    precision is microseconds - sub-microsecond ticks would round.
  - *Grant/revoke/audit over real SQL*: PUT grants admin (200, wire
    assignment `{ userSub, role }`), the listing shows it, one
    `role.granted` row (actor = the seed-admin sub, target
    `weather:pg-user`, detail `{"role":"admin"}`, timestamp read back
    Kind=Utc); DELETE removes the row and writes `role.revoked` with the
    REMOVED role in detail. Snake_case tables, the FK, index and parameter
    binding all exercised through the production mapping under the exact
    endpoint code the InMemory suite covers.
  - **Concurrent-PUT race, observed (5 consecutive runs): every run
    resolved as exactly one 200 + one 500** - the loser's INSERT hits the
    unique index and `GlobalErrorMiddleware` answers the SAFE
    `INTERNAL_ERROR` envelope (no exception type, no stack trace on the
    wire; asserted). The winner order varies (both `200/500` and
    `500/200` observed), and no run produced two 200s: under TestServer
    the two PUTs overlap reliably, so the upsert's read-then-insert race
    is the NORM, not an edge case. The endpoint stays UNCHANGED - this is
    the accepted iteration-one posture, now pinned by a test at the SAFETY
    level: it asserts that at least one grant lands, that exactly one
    grant row survives (carrying one of the two REQUESTED roles - not an
    upsert drift), and that every non-200 answer is the safe
    `INTERNAL_ERROR` envelope with no exception type or stack trace on the
    wire. The exact `200/500` pair itself is observed-and-logged at
    diagnostic verbosity, NOT asserted - a non-overlapping pair
    legitimately yields two 200s (the second PUT upserts in place) and the
    assertions accept that too - so future runs keep the record checkable
    without asserting timing-dependent outcomes.
- **Surprises, recorded:** (1) Testcontainers 4.16 deprecates the
  parameterless `PostgreSqlBuilder()` - CS0618 is fatal under
  `-warnaserror`, so the image goes in the constructor
  (`new PostgreSqlBuilder("postgres:16-alpine")`). (2) The EF
  internal-service-provider heuristic warning applies here too - every
  fresh database builds one Npgsql provider, and the process had already
  run 100+ InMemory hosts - so the factory ignores
  `ManyServiceProvidersCreatedWarning` for the reason the InMemory
  factories already state. (3) `NpgsqlConnection`/`PostgresException` are
  consumed transitively (via Portal.Api's provider reference), the same
  posture the Task 3 entry recorded for the EF runtime packages.
- **The factory-swap block is now copied THREE times - a Task 14
  obligation, recorded before a fourth copy appears.** The
  `RemoveAll<DbContextOptions<PortalDbContext>>` + re-`AddDbContext` +
  test-scheme + JwtBearer challenge/forbid redirect block now exists in
  `WeatherPortalApiFactory`, `SubAppsPortalApiFactory` and the real-Postgres
  `RealPostgresPortalApiFactory` (each copy differing only in the provider
  and its option details; the anonymous and unreachable-database variants
  deliberately do not swap the DbContext). Task 14's E2E wiring MUST lift
  the shared pattern into `PortalApiTestFactory` - a protected helper or
  base-level swaps parameterized by the provider - before the Playwright
  harness would copy it a fourth time.

## 2026-11-18 - E2E, accessibility, stylelint and Lighthouse (Task 14, iteration one's final task)

The last task of the plan, executed against the LIVE stack (compose up,
API on :5000, Vite on :5173). What was built, chosen and - in two cases -
discovered:

### Part 1 - the factory lift (the recorded obligation, honored first)

- **`PortalApiTestFactory` gained four opt-in helpers:**
  `SwapPortalDbContext(builder, configure)` (RemoveAll + re-AddDbContext +
  the `ManyServiceProvidersCreatedWarning` ignore), `UseTestAuthScheme`
  (registers the header-driven TestAuthHandler scheme),
  `RouteAuthOutcomesToJwtBearer` (the challenge/forbid redirect PostConfigure
  that lets suites observe the production envelope writers) and
  `UseSeedAdmins` (the `Portal:SeedAdmins` test-realm pair). The three
  whole copies are gone: `WeatherPortalApiFactory`, `SubAppsPortalApiFactory`
  and `RealPostgresPortalApiFactory` now compose the helpers, and so does
  `AuthenticatedPortalApiFactory`'s partial copy (scheme-only - its suites
  pin data shapes, not the 401/403 envelopes, so it deliberately does NOT
  call the redirect helper). One behavioral delta, benign and recorded:
  `AuthenticatedPortalApiFactory`'s DbContext swap now ALSO ignores
  `ManyServiceProvidersCreatedWarning` like every other variant - strictly
  safer (the warning only ever threw when not ignored), and the class
  builds at most a handful of hosts anyway.
- **`SeedAdminSub` moved off `WeatherPortalApiFactory` to the neutral
  base** (with `SeedAdminUsername` beside it): three factories and two test
  files referenced the weather factory's constant; the value lives with the
  auth-test infrastructure that configures it. `SubAppsEndpointsTests`' own
  `AdminSub` constant re-points at it. `AnonymousPortalApiFactory`'s
  special posture (removes ALL hosted services, swaps nothing) is untouched.
- Suites after the lift: 164 non-Docker + 5 Docker-gated, all green.

### Part 2 - the Playwright harness and what the first full-stack run surfaced

- **Five projects, not two:** desktop 1280x800 on Chromium, Firefox AND
  WebKit, plus iPhone 13 (390x844) on Chromium and WebKit (WebKit ≈ iOS
  Safari, the phone the 16px-input rule exists for). WebKit installed fine
  on this Windows workstation (27.2, playwright build 2388) - no WebKit
  fallback to record. `workers: 2` is safe because the ONLY
  server-state-writing flow (Role Admin's grant/revoke) targets a
  **per-project userSub** (`e2e-<project>-sub`): two projects can never
  race the same `user_sub_app_roles` row - the exact concurrent-PUT unique
  -index race the real-Postgres suite pinned. Retries: 1 on CI, 0 locally.
- **Storage-state reuse was considered and rejected:** the OIDC user store
  is `sessionStorage`, which Playwright's `storageState` does NOT capture,
  so a saved session would not survive context reuse - every test pays the
  real Keycloak PKCE redirect (~2-4s), which keeps each test an honest
  from-scratch journey.
- **The browser-level geolocation mock drives the real seam, as designed.**
  `test.use({ geolocation, permissions: ['geolocation'] })` with Bentonville
  town square (36.3525, -94.2188); `useGeolocation` reads
  `navigator.geolocation` at call time, so the context mock injects cleanly.
- **E2E finding (environmental, recorded): a bare "Bentonville" can never
  resolve in the search fallback.** The Census Geocoder's
  `locations/onelineaddress` API matches STREET addresses only - verified
  live through the API: `Bentonville, AR` → 0 results, `1400 SE Walton
  Blvd, Bentonville, AR` → 1. The task sketch's "type Bentonville → pick
  result" premise does not hold against the real upstream, and the app is
  behaving CORRECTLY (the no-results state). The spec therefore asserts the
  no-results state for the bare city name AND completes the journey with a
  street address.
- **E2E finding (engine, fixed in the spec): Firefox hangs the
  geolocation denial.** With no permission granted, Firefox's headless
  permission prompt PENDS forever (Playwright exposes no deny API for
  Firefox), so `getCurrentPosition` never resolves and the page sits in
  `locating`. Chromium/WebKit auto-deny and need nothing. The spec's
  beforeEach stubs `navigator.geolocation` through `addInitScript` on
  Firefox only - the same seam the app reads - with an error callback
  carrying PERMISSION_DENIED.
- **E2E finding (engine + tool, the sharpest one): axe 4.14 crashes the
  Firefox 159 content process on the role-admin page, ~40-50% of runs.**
  Symptom: `frame.evaluate: Page crashed`, sometimes surfacing one action
  later as `locator.fill: Page crashed`; the browser stderr showed
  `GFX1-: RenderCompositorSWGL failed mapping default framebuffer`. The
  bisect chain (journey-without-axe: 8/8 green; axe on other pages: 5/5
  green; subsets and prefs: dead ends) ended at an upstream report filed
  six days earlier: dequelabs/axe-core#5549 - axe 4.14.0 reads the ARIA
  element-reflection property `ariaLabelledByElements`, and **Firefox 159
  (Playwright build 1572) crashes the content process when that property
  is read**, reproduced upstream on Linux CI and Windows. The role-admin
  page is the only page in the portal using `aria-labelledby` (the two
  section headings), which is why only its scan crashed. Fix pending
  upstream (attribute-first read, axe-core#5561, not yet released).
  Resolution: `@axe-core/playwright` pinned EXACTLY **4.12.1** (the
  pre-reflection read) - stress-verified 10/10 green on the exact
  scenario that crashed ~50% with 4.14.0 - with an upgrade note: move to
  the first release carrying #5561 and delete the pin. No app code was
  weakened; the scan keeps FULL coverage on every engine.
- Results: **35 passed, 5 viewport-conditional skips, 0 failures** across
  all five projects (~2.3 min, workers 2). `scripts/run-e2e.ps1` +
  `npm run e2e` / `e2e:headed` / `e2e:stack` orchestrate
  compose-if-down → API → Vite → Playwright and tear down ONLY what the
  script started (an already-running dev stack stays up).

### Part 3 - axe, stylelint, Lighthouse

- **axe helper:** `checkA11y(page, label, testInfo)` scans the WCAG 2.x
  A/AA tag set with the zero-CRITICAL policy; criticals fail with rule id +
  selectors, and ALL violations (any impact) attach to the HTML report as
  JSON, so non-critical debt is visible without failing. The
  best-practice tag set is deliberately out of scope for iteration one
  (recorded): the design's gate is WCAG A/AA criticals.
- **axe found zero critical violations** on all four scanned surfaces
  (Home signed-in, Weather report in both geolocation and search states,
  Role Admin, 404) across all five projects.
- **Lighthouse found one real gap axe's tag set did not:** the signed-out
  surface rendered NO `<main>` landmark (`landmark-one-main`, weight 3).
  Fixed in the app, not the config: `AdsAuthOverlay` (the shell's
  whole-portal sign-in gate AND the guards' denial/failure surface) now
  renders `<main>` as its root - it genuinely REPLACES the page's primary
  content wherever it renders - and the shell's and guard's loading
  skeletons are wrapped in `<main>` too. The ErrorBoundary already had
  one. Result: **every reachable state renders exactly one main
  landmark**, and the 148-test frontend suite passed unchanged.
- **Measured Lighthouse numbers (mobile, 3 runs, signed-out shell):**
  performance 100, accessibility 100, best-practices 100 (LCP 0.8s, TBT
  0ms, CLS ~0.001) - BEFORE the landmark fix a11y measured 96. The plan's
  ≥90 floors are asserted as BLOCKING errors in `lighthouserc.json`; the
  warn-posture contingency was NOT needed, and is recorded here only as
  the alternative that was prepared for (a backend-dependent TBT dip).
  The measured surface is the honest static shape: the app fires no API
  call before sign-in (pinned by `App.test.tsx`), so the auth gate IS the
  page.
- **Build-time env discovery (Lighthouse would have lied otherwise):**
  `vite build` runs in production mode and does NOT read the committed
  `.env.development`, so a plain `npm run build` produces a bundle whose
  `lib/oidc` loud-guard throws at boot - a BLANK page. `npm run build` is
  green either way; only the RUNTIME shows it. The Lighthouse path
  (scripts/run-lighthouse.ps1 and the CI job) therefore sets the two
  committed dev values (`VITE_OIDC_AUTHORITY`, `VITE_OIDC_CLIENT_ID`) on
  the build step. The P6M build-time env contract (design §11) already
  requires exactly this; only the local-static-build case was a trap.
- **stylelint rule set** (16.23.1 + config-standard 39, both exact-pinned
  after the first attempt at stylelint 17 hit its formatting-rule
  removal): `selector-class-pattern` enforces the ads BEM shape
  (`^ads-[a-z0-9]+(?:-[a-z0-9]+)*(?:__[a-z0-9]+(?:-[a-z0-9]+)*)?(?:--[a-z0-9]+(?:-[a-z0-9]+)*)?$`
  - quoted verbatim from .stylelintrc.json), `keyframes-name-pattern`
  the same prefix, `declaration-property-value-disallowed-list` bans raw
  hex/rgb(a)/hsl(a)/color-mix/hwb on the color-bearing properties
  (color, background, background-color, background-image, border and
  border-color + longhands, outline and outline-color, accent-color,
  caret-color, column-rule-color, text-decoration-color, text-shadow,
  fill, stroke, box-shadow - the value regexes catch the color inside
  the shorthand values) AND on custom-property declarations made outside
  the token block: a `/^--/` property key catches `--ads-x: #fff` in any
  other rule, the one raw-color channel the property list alone left
  invisible (review finding; proven in both directions with sabotage
  files). The `:root` token block stays exempted by ONE
  stylelint-disable/enable pair - the block is the single exempt region
  by design, now for both keys; .stylelintrc.json is strict JSON and
  cannot carry this note, so the stance is recorded here and in the
  comment above the ads.css disable pair. `declaration-no-important` is
  clean (the corpus has none), and **two-space indentation is enforced
  by a repo-local plugin**
  (`frontend/tools/stylelint/gts-indent-2-spaces.mjs`, AST-based so
  comment continuation text and multiline value continuations are not
  false positives) because core stylelint dropped its formatting rules in
  v16 and `stylelint-config-stylistic` is NOT on the Ashley Artifactory
  npm feed (404, verified 2026-11-18). Rules that fight the corpus's
  documented conventions are explicitly disabled, not silently loosened:
  full-form hex and 0-1 alpha in the token block (palette readability),
  `min-width:` media syntax (the mobile standard's own notation),
  camelCase `currentColor` and font-stack keywords, the early shared
  focus-ring rule that trips `no-descending-specificity`. The gate was
  proven in BOTH directions: the committed corpus is clean (exit 0) and a
  scratch violation file produced exactly the expected eight errors.
  Known, accepted gap: CSS named colors (`color: red`) are not banned -
  out of the recorded "raw values" scope (hex + functional notations);
  the corpus uses none.
- **Named-color note aside, the corpus needed ZERO stylelint fixes** - the
  Task 12/13 token discipline held up under enforcement.

### CI wiring

- **The exiting-1 e2e skeleton is replaced by the real job** (dispatch-only
  for iteration one): a `postgres:16-alpine` service container on the
  compose credentials; **Keycloak 26.8.2 as a step-launched container**
  because GitHub service containers cannot pass `start-dev --import-realm`
  arguments - the repo's realm file is mounted exactly as compose mounts
  it; wait-for-discovery and wait-for-API loops (the API step sets
  `ASPNETCORE_ENVIRONMENT=Development` explicitly - the
  `--no-launch-profile` lesson from this same session: Production mode
  fails WeatherOptions' fail-fast validation); `npm ci` + `npm run build`
  (which typechecks the E2E specs via `tsconfig.e2e.json`, now part of
  `tsc -b`) + `npx playwright install --with-deps` + Vite in the
  background + `npx playwright test`; report and traces upload on failure.
  **Dispatch-gated, not PR-blocking, for iteration one** - the Keycloak
  container start and the five-browser matrix need one live validation
  run that only a push can provide; the first push validates it, and
  promoting it to `pull_request` afterwards is a settings change, not a
  code change. **axe rides this job** (the scans are embedded in the E2E
  specs) and inherits its gating - design §10's "accessibility on every
  PR" is therefore PARTIALLY live for iteration one: the WCAG A/AA
  criticals gate on the PR jobs is stylelint + the unit-suite assertions;
  the browser-level axe gate ships dispatch-gated. Recorded as accepted
  for iteration one.
- **Live-upstream E2E posture, recorded BEFORE any gating promotion:** the
  weather specs deliberately hit the LIVE upstreams end to end -
  api.weather.gov (points → forecast) and the Census Geocoder (the
  search fallback) - because the suite's design intent is the REAL
  seams; the browser-level geolocation mock is the one faked seam. The
  accepted consequence: when either upstream misbehaves (rate limit,
  outage, schema drift), the e2e job can flake through no fault of the
  portal; today that exposure is contained by the job being
  dispatch-only. **Recorded gate, not open work: before promoting the
  e2e job to `pull_request` gating, do exactly ONE of** - (a) accept and
  record an explicit flake budget (the tolerated retry/flake rate and
  why), or (b) add an API-level stub switch selected by configuration
  and point CI at it - the backend already carries both halves of the
  pattern to copy: the recorded-fixture stub handlers
  (`backend/tests/Portal.Api.Tests/Integration/WeatherTestHandlers.cs`)
  and `WeatherOptions`' config-overridable `BaseUrl`/`GeocoderBaseUrl`
  ("point at a stub without code changes"). Local runs stay live either
  way; the choice only changes what CI executes.
- **stylelint joined the frontend job** as a blocking step (cheap,
  deterministic, no browsers). **The lighthouse job is dispatch-only with
  `continue-on-error: true`** - advisory for iteration one: local runs
  measure 100/100/100, but shared runners can dip performance on noise,
  and the first live validation should not red on it. Promote to blocking
  once the numbers are observed in CI. No nightly `schedule` cron was
  added - it would fire before the first manual validation proves the
  stack wiring; add it with the first successful dispatch run.

## 2026-12-01 - Merged-serve mode: one image serves the SPA and the API (DEV1/P6M prep)

Phase 1 of the DEV1 (P6M a1p-apps) deployment makes the app a proper
single-image PlatformApplication (Ashley Deployment Standards v2.1.2): a
multi-stage `Dockerfile` at the repo root builds the SPA (node:24-alpine),
publishes the API (dotnet SDK 8.0), and merges `frontend/dist` into the
runtime image at `/app/wwwroot` (aspnet:8.0, non-root `app` user).

- **The mode is a fact of the filesystem, not of configuration.** Program
  activates merged-serve only when `{ContentRoot}/wwwroot` exists - the
  container image puts it there; `dotnet run` (launchSettings, :5000) and the
  default test factories have no wwwroot and stay API-only. No config key can
  accidentally half-activate the mode, and local dev is unchanged: Vite on
  :5173 with its /api proxy stays the dev frontend surface.
- **Static files run AFTER the auth middleware** (platform guidance), but the
  SPA assets stay public: a static-file request matches no endpoint, so
  authorization has nothing to evaluate, and `UseStaticFiles` short-circuits
  only for real files under wwwroot. Every `/api` endpoint keeps its own
  `RequireAuthorization` - pinned by a merged-mode test that asserts the
  anonymous 401 envelope on /me.
- **Unmatched `/api/*` keeps the plain API 404, never the shell.** The SPA
  fallback (`MapFallbackToFile("index.html")`) would otherwise answer EVERY
  unmatched path with index.html and 200. An explicit `/api/{**catch}`
  endpoint returning the plain 404 wins endpoint selection over the fallback
  (literal prefix > catch-all), preserving the 2026-11-16 decision that API
  404s stay plain - the same empty-body 404 as API-only mode, asserted in
  both modes. `/health/{**catch}` gets the same guard: a probe pointed at
  the wrong port must never be answered with a 200 HTML page.
- **The image bakes no environment-specific values.** The SPA build runs
  with no `VITE_*` env (runtime config replaces them - next entry); the API
  stage bakes nothing per-env either. One digest serves every environment.

## 2026-12-01 - Runtime OIDC config: `/api/v1/config` wins, `VITE_*` is the fallback

The SPA can no longer bake its Keycloak authority/client id at build time
(one digest, many environments). New public endpoint `GET /api/v1/config`
answers `{ data: { authority, clientId }, meta }` in the standard envelope,
`Cache-Control: public, max-age=300`, unauthenticated by design (it is what
teaches the SPA where to sign in), sourced from the SAME
`Authentication:Keycloak:*` configuration keys the backend's JwtBearer
options read - one source of truth, no second copy to drift. These values
are configuration (URLs and an id), not secrets; the same values ship inside
every SPA bundle today. A host booted without the keys answers the safe 500
`CONFIGURATION_MISSING` envelope.

- **Precedence: runtime endpoint WINS; `VITE_*` env is the fallback** used
  only when the endpoint is unreachable or malformed (dev API down, `vite
  preview` without the API, unit tests). When neither exists the boot fails
  LOUDLY - the old import-time guard's posture, relocated to config
  resolution. `.env.development` stays committed for local dev; a production
  build succeeds with no `VITE_*` env set (verified - it is the
  container-build condition).
- **The loader runs on a raw `fetch`, not `apiFetch`**: it executes before
  any auth exists (no token provider is wired yet) and must stay independent
  of the api module so the boot seam is testable with a bare fetch mock.
- **AuthProvider boot phases**: loading (skeleton, children NOT mounted - a
  config-less UserManager cannot start a sign-in), ready (manager built from
  the resolved config), error (full-page surface with a reload affordance -
  reached only when both sources fail). The loading/error surfaces reuse the
  established skeleton and error-boundary patterns, and App boot tests pin
  endpoint-first boot, the skeleton phase, and the error surface.
- **Lighthouse posture unchanged**: `run-lighthouse.ps1` still bakes the
  env values; under `vite preview` the /config fetch fails (no API running),
  the env fallback decides, and the measured surface is the same shell as
  before.

## 2026-12-01 - Health contract: `/health/readiness` on its own port (8081), plain and unauthenticated

Per the deployment standard (serve health on a separate port with no
authentication; a static healthy response is acceptable to start):

- `AddHealthChecks()` carries one static healthy check tagged `readiness`.
  Deliberately NOT a database check: a readiness probe that fails when
  Postgres blips takes every replica out of rotation at once; real
  dependency checks come later and only if they SHOULD pull the pod.
- The endpoint is mapped with `RequireHost("*:8081")` against the second
  `ASPNETCORE_URLS` binding the image sets (`http://+:8080;http://+:8081`).
  The port comes from config key `HealthChecks:Port` (default `8081`) - the
  ONE value the image and the manifest must keep in sync; a moved port moves
  the endpoint (config-driven, proven by test).
- **The probe contract is plain**: 200 `Healthy` as text/plain, no envelope,
  no `API-Version` header, no auth. On the app port the probe path is NOT
  routed - plain 404 in API-only mode (no endpoint), the `/health` catch-all
  in merged-serve mode (never index.html).
- **Test strategy**: TestServer binds no sockets, so the integration tests
  exercise the same selection layer a real two-port Kestrel run does - the
  request's Host header (`localhost:8081` matches `*:8081`; `localhost:5000`
  does not). The real socket behavior is verified against the built
  container (curl both ports); the Docker-gated confirmation suite is
  untouched.
- launchSettings now binds BOTH `http://localhost:5000` and
  `http://localhost:8081` (the API surface stays :5000; Vite's proxy is
  unchanged), so local dev can exercise the real health port.

## 2026-12-01 - Backing-service (CNPG) connection details arrive as injected env vars

Per the deployment standard's Backing Services section, the platform grants
Postgres through `resourceRequirements` and INJECTS connection details as
`{RESOURCENAME}_{TOKEN}` environment variables - UPPER_SNAKE, for
`resourceName: portal` that is `PORTAL_HOST`, `PORTAL_PORT`,
`PORTAL_DBNAME`, `PORTAL_USERNAME`, `PORTAL_PASSWORD`. The application
assembles the connection string; connection details are NEVER hand-written
into `spec.config`, a secret, or an env file.

- `Portal.Core.Data.PortalConnectionString.Resolve(...)` is the pure
  resolution function (unit-tested in Portal.Core.Tests without a host):
  `PORTAL_HOST` present -> assembled Npgsql string with `PORTAL_PORT`
  optional at the 5432 default; absent -> the conventional
  `ConnectionStrings:Portal` fallback verbatim (local compose/dev posture,
  unchanged); neither -> null, preserving today's fail-at-first-use behavior.
- **A partial injection fails the boot LOUDLY** (host set but
  dbname/username/password missing, or a non-numeric port): a mis-keyed
  connection discovered at first request is the expensive failure mode.
  Program resolves the string eagerly, outside the DbContext lambda.
- **Values are escaped per connection-string rules** (quoted when they
  contain `;`, quotes, `=`, parens or surrounding whitespace; embedded double
  quotes doubled): the generated CNPG password is arbitrary, and a raw splice
  would silently change the parsed credentials. Round-trips are asserted
  through the BCL connection-string parser (the rules Npgsql follows).
- Phase 2's manifest must request the resource under exactly
  `resourceName: portal` - the constant is pinned in code and by test, so a
  rename cannot drift silently away from the env-var prefix.

## 2026-12-01 - E2E harness robustness: SDK-less dotnet on PATH and Vite's stdin EOF exit (DEV1/P6M prep verification)

Two environment interactions surfaced while verifying the platform-readiness
work through `scripts/run-e2e.ps1` (both fixed in the script, neither is an
app change):

- **A PATH `dotnet.exe` without an SDK is not a working dotnet.** This
  workstation carries `C:\Program Files\dotnet\dotnet.exe` with NO SDKs; it
  passes the script's old `Get-Command dotnet` repair check and then fails
  `dotnet run` with "No .NET SDKs were found" - the API never came up and
  the run died at the wait. The repair now PREFERS the documented
  `%LOCALAPPDATA%\Microsoft\dotnet` install whenever it exists (the README
  prerequisite note records the same gotcha for humans).
- **The Vite dev server exits when its stdin reaches EOF.** A
  non-interactive host (CI step, agent harness, `Start-Process` with no
  console) hands the child a closed stdin and Vite dies silently MID-SUITE -
  observed as 12 passing tests followed by 26 "Could not connect to server"
  failures. The script now starts its children through
  `System.Diagnostics.Process` with an OPEN stdin the script holds for its
  lifetime, so the dev server survives the whole matrix. Interactive
  terminal runs never saw this because a console's stdin never closes.
  (Amended 2026-12-02: the original sentence also credited "draining
  stdout/stderr" scriptblock handlers - a mechanism that did not survive
  review. The full matrix did NOT pass through the script until the
  2026-12-02 fix below; see that entry for the defect and the verified
  runs.)

## 2026-12-01 - P6M Phase 2: the `.platform` manifests and the CI deployment pipeline (DEV1)

Phase 2 of the DEV1 deployment: `.platform/kubernetes/` (base + dev/stg/prd
overlays), `.github/workflows/build.yaml` + `promote.yaml`, the Key Vault
sync tooling, and the root `VERSION` file. Written against the deployment
standards v2.1.2 (consulted via the `ashley-standards` MCP
`get_deployment_standards` - the response carried no standard id/version
envelope, so the corpus footer's "Version: 2.1.2" is the recorded reference)
and the `ashley-cloud-p6m-platform-application` skill's templates. The
choices that a future task will trip over:

- **The name chain is pinned four ways on `gts-portal`.** The
  `spec.deployment.image` placeholder is the SHORT name (`gts-portal:latest` -
  a registry-prefixed placeholder is never matched by the digest pin and
  fails the pod with `InvalidImageName`); the workflows'
  `IMAGE_NAME`/`APPLICATION_NAME` equal it; the dispatch's
  `directory-name` equals the org `.platform` folder
  (`kubernetes/gts-portal`). The standards section 9a reproduction was run
  locally (a kustomization consuming the dev overlay with a pinned
  `sha256:000...0` digest renders
  `ashleyfurniture.jfrog.io/a1p-apps-docker-local/applications/gts-portal@sha256:...`).
- **`spec.secrets` is OMITTED, and that is the decision.** The app reads no
  secret environment variables: the SPA signs in itself (public PKCE client)
  and the API validates Keycloak JWTs - authority and client id are
  configuration that ships in every SPA bundle - while the Postgres
  credentials arrive from the CNPG injection, not a vault. The standard's
  "keys from the env vars the app reads" rule therefore yields an empty set
  and an empty secrets block is omitted rather than written; no vault is
  provisioned until a real secret arrives. `scripts/keyvault-env-sync.py`
  is staged anyway with `ALLOWED_KEYS = set()` (any push is refused until a
  key is declared) plus a keys-only `.env.example` and a folder-scoped
  `.gitignore` - the root `.gitignore` keeps ignoring only bare `.env`
  because `frontend/.env.development` is intentionally committed.
- **`resourceName: portal` is a code contract, not a manifest choice.**
  Phase 1 pinned `PortalConnectionString.ResourceName = "portal"` and its
  tests pin the injected variable names (`PORTAL_HOST/PORT/DBNAME/USERNAME/
  PASSWORD`); the manifest must request the resource under exactly that
  name or the prefix drifts away from the code silently.
- **Per-env CNPG sizing lives in the patches; the patches restate the FULL
  entry.** `resourceRequirements` is a list and the CRD carries no
  guaranteed merge key for it, so a partial patch entry would REPLACE the
  base list and silently drop `dbName` - dev/stg/prd restate
  resourceType/provider/resourceName/dbName and vary only the sizing
  parameters. Dev sets `instances: "1"` - legal only because dev-cluster
  data is regenerable (the standard's throwaway-dev exception, stated in a
  comment); stg/prd keep the default 3 (TODO-marked for a sizing decision)
  and never turn backups off. `nodeCapacityType: "on-demand"` (the
  database-is-state placement rule) sits in base AND in every patch for the
  same replace-not-merge reason.
- **The per-env Keycloak keys are ABSENT, not placeholder-valued.** A
  `TODO(identity-team)` comment marks where
  `Authentication__Keycloak__{Authority,Audience,ClientId}` go once the
  identity team registers the DEV1 client (ticket drafted); until then the
  API boots and `/api/v1/config` answers the designed
  `CONFIGURATION_MISSING` 500 envelope. A placeholder value would LOOK
  configured while pointing OIDC at a nonexistent realm - the silent
  failure the standards' TODO discipline exists to prevent. Same posture
  for the ingress hostname: no `hostnames` entry (the default hostname is
  generated on first deploy), pin it from the cluster's HTTPRoute
  afterwards, and the client's redirect URI must match it exactly.
- **`Weather__NwsUserAgent` is the one REQUIRED config key**, and it is
  env-neutral, so it lives in base - with a clearly-marked
  `TODO(confirm-contact)` placeholder address (NWS asks for a contactable
  UA identity) that must be replaced before the first deploy.
- **`readOnlyRootFilesystem: true`** is set under `spec.deployment` - the
  field's existence is confirmed by the ashley-cloud-p6m-crds field capture
  (pulled from afi-data-ai-dev-eastus, 2026-11-03), NOT from the a1p-apps
  cluster; confirming it against `kubectl get crd
  platformapplications.meta.p6m.dev -o yaml` on the target cluster is on
  the verify-time list, as is the CNPG parameter set via
  `kubectl get resourcecapability -o yaml` (no target-cluster access during
  authoring).
- **build.yaml is the skill template's shape, adapted for dotnet+node.**
  Kept: the platforms matrix on native per-arch runners (never qemu), the
  push-by-digest + `imagetools create` multi-arch assembly, the release
  carrying `digest.txt` (what promote.yaml consumes), and the
  master-gating of every release step. Replaced: no test job (ci.yml owns
  tests on push and PR; job names do not collide), no
  `js-pnpm-docker-build-publish` (pnpm-specific), the version source is a
  root `VERSION` file (the csproj carries no `<Version>`; the template's
  `uv version` equivalent is a bash bump committing
  `[skip ci] Bump version to X.Y.Z` and tagging `vX.Y.Z`), and the Docker
  build's `--secret id=npmrc` mount is composed from the REPOSITORY secret
  `ARTIFACTORY_NPM_TOKEN` - the same secret ci.yml's frontend job
  authenticates `npm ci` with, not a new name. The template's
  `p6m-actions/token-exchange@v2` step is carried verbatim (its exact
  behavior is not documented in the materials at hand; it is the template's
  identity step before Cut Version, and removing it without platform-team
  sign-off was the bigger risk). The dispatch action is pinned **`@v1`**,
  aligned to the skill template's `platform-application-manifest-dispatch@v1`
  (an earlier draft used `@main`; the template is the reference material and
  pinning a version is the safer posture). The template's
  `pull_request: {}` trigger is dropped by decision: PR validation is
  ci.yml's job.
- **First-deploy expectations recorded in the README**: CNPG provisioning
  and the digest pin both take minutes; the pod is Ready without the
  database (the seeder logs its failure non-fatally), so the honest failure
  before identity registration is a healthy pod whose `/api/v1/config`
  answers `CONFIGURATION_MISSING`.

## 2026-12-02 - E2E harness: the output-drain delegates had no runspace and killed the harness; output redirection moved to cmd (review fix)

The 2026-12-01 "E2E harness robustness" entry above records the held-stdin
redesign and originally claimed the dev server "survives the whole matrix" -
written before any script-mediated full run had survived that mechanism.
The first cut of `Start-HeldProcess` drained the child's
`RedirectStandardOutput`/`RedirectStandardError` pipes with
`[System.Diagnostics.DataReceivedEventHandler]` scriptblocks, and .NET
raises those delegates on THREADPOOL threads, which carry no PowerShell
runspace: the first line of child output threw "There is no Runspace
available to run scripts in this thread", the unhandled threadpool
exception ended the whole PowerShell process (0xE0434352), and the harness
died before Playwright ever started - reproduced deterministically under
`pwsh -NoProfile -File`.

- **Output is now redirected by cmd, not .NET.** Every child runs as
  `cmd /d /c <command> > "<log>" 2>&1`: cmd owns the log-file handle as
  ordinary OS redirection, `RedirectStandardOutput`/`RedirectStandardError`
  stay `$false` (no .NET pipes exist at all), and the held stdin remains
  the only redirected stream - the reason the function exists. The
  invocation is one raw `.Arguments` string, the single form
  `ProcessStartInfo` supports on BOTH hosts, so the 2026-12-01
  `ArgumentList` fallback branch retired with the redesign (the dual-stack
  `Wait-ForHttp` patch is untouched). One quoting probe matters: a quoted
  redirect target inside the raw string reaches cmd intact, but a target
  carried through an argument-joining layer is escaped to `\"` and cmd
  rejects the line ("The filename, directory name, or volume label syntax
  is incorrect") - probed both ways on both hosts.
- **The 5.1 tree-kill was silently broken too.** `Process.Kill($true)`
  (entireProcessTree) is .NET Core 3.0+ only; under .NET Framework it
  throws "Cannot find an overload for Kill and the argument count: 1" and
  the old empty catch leaked the whole child tree on every 5.1 run (probed
  2026-12-02). `Stop-HeldProcess` now falls back to `taskkill /T /F` when
  the overload is missing.
- **A tree kill can shed its leaf.** A pwsh 7 verification run's
  `Kill($true)` took the API tree but left Vite's node listening on :5173
  (the cmd -> node(npm) -> cmd -> node(vite) chain walks live parent PIDs,
  and an intermediate can exit mid-kill). Teardown therefore ends with a
  port sweep that kills the OWNER of a still-listening port - guarded by
  the started-here process variables, so a server the script merely
  adopted is never touched.
- **And the IPv6 port probe was blind under 5.1.** `Test-PortListening`'s
  dual-stack probe (cb50b57, validated under pwsh only) cannot work on
  .NET Framework: a default `TcpClient` is IPv4-only and connecting an
  IPv6 literal always fails, so the first 5.1 full-matrix attempt sat out
  its whole 120s Vite wait while vite.log showed the VITE banner and live
  HMR reloads. The client is now built with the target's address family
  (probed against a live ::1-only listener: default `False` /
  family-explicit `True` on 5.1; both `True` on pwsh).

Verified through the script on BOTH hosts after the fix:

- `powershell -ExecutionPolicy Bypass -File scripts\run-e2e.ps1` (5.1):
  the FULL matrix - **35 passed / 5 skipped / 0 failed** - the first
  complete script-mediated run.
- `pwsh -NoProfile -File scripts\run-e2e.ps1 -- --project=desktop-chromium`
  (7.4): **7 passed / 1 skipped / 0 failed**.
- Teardown leaves no orphans on either host (both :5000 and :5173 freed,
  no node/cmd/dotnet survivors), and the redirected logs capture the
  children: vite.log carries the VITE banner, api.log the API's request
  log.
- Untouched-code sanity: backend 209 (33 Weather + 47 Core + 129 Api) and
  frontend 158 suites green (the README's "164" predates the suite's
  growth).

## 2026-12-02 - Code-quality review fixes: cache header, CNPG error detail, quoting predicate, workflow guard (review fix)

The code-quality review of `18213e4..70dd53b` returned only Minor/Nit
findings; each applied with its test or verified render, nothing outside
scope:

- **`/api/v1/config` sets `Cache-Control` on the success path only.** The
  directive was assigned before the misconfiguration branch, so the
  `CONFIGURATION_MISSING` 500 carried the same explicitly cacheable header -
  a cached failure pinned at every proxy for five minutes. The assignment
  moved below the null/misconfiguration check, and a negative assertion in
  `PortalConfigEndpointsTests` pins that the 500 carries no `Cache-Control`
  at all (the review noted no test would have caught the regression).
- **The partial-injection message names WHICH variables are missing.**
  `PortalConnectionString.Resolve` said "PORTAL_DBNAME, PORTAL_USERNAME and
  PORTAL_PASSWORD must all be injected too" even when only one was absent.
  The message now interpolates `string.Join(", ", missing)` over the fixed
  variable NAMES - built from the `*VariableEnv` constants so a rename
  cannot drift from the message, and values are never interpolated (no
  secret can reach the text). A new theory pins the exact behavior: a
  single-missing message names only that variable, the all-missing message
  names all three.
- **`Escape` quotes whitespace of any kind and control characters.** The
  predicate covered space-only padding while the doc comment claimed BCL
  builder semantics. Probed on the target runtime (.NET 8.0.34): an
  UNQUOTED `\tpass\t` arrives at the parser as `pass` (leading/trailing
  whitespace TRIMMED - the credential silently changes), and an unquoted
  value carrying a control character (SOH, ESC) makes the parser REJECT the
  string outright ("Format of the initialization string does not conform to
  specification"). The predicate now quotes on leading/trailing
  `char.IsWhiteSpace` of any kind (`value.Trim() != value`) and on any
  `char.IsControl`; round-trip theories pin `\tpass\t`, `pa\u0001ss` and
  `pa\u001Bss` through the BCL parser - each red before the fix, green
  after.
- **build.yaml carries a workflow-level concurrency guard** (`group:
  build-${{ github.ref }}-release`, `cancel-in-progress: false`): two
  near-simultaneous master pushes now QUEUE rather than both read the same
  VERSION and race the tag push. Tradeoff, stated in the workflow comment:
  a queued release waits for the previous one's release tail - correct,
  because canceling the ACTIVE run could strand a version cut that already
  pushed its bump commit and tag. The group is per-ref, so a side-branch
  dispatch never queues behind a master release.
- **run-e2e.ps1 comment/format nits only (no behavior change):**
  `ConvertTo-ProcessArgument`'s comment now names its real consumer
  (cmd.exe, not the CRT - `%VAR%` expansion and `^`/`&` need cmd-level
  escaping; `-WorkingDirectory` is what keeps the space-containing repo
  path out of the command line), the inner `finally { Pop-Location }` and
  the outer `finally` split onto separate lines, and the empty `elseif`
  dotnet-repair branch was dropped with its comment folded above the `if`.
  Parse-checked clean under Windows PowerShell 5.1 and pwsh 7.

README: one recovery line added near the merge-to-deploy flow - the version
cut runs BEFORE the image build, so a failed image job leaves the bump
commit and `v<version>` tag behind; recovery is delete the tag and re-run
(the re-run cuts the next patch version from the already-bumped VERSION).

### Follow-up dispositions (recorded, deliberately NOT fixed here)

- **SHA-pin the third-party GitHub Actions** (currently major-tag pins;
  the workflows hold write permissions): pending the org's accepted pin
  policy - hardening ahead of an org rule would churn every workflow on the
  next pin refresh.
- **`promote.yaml` `permissions: contents: write` -> `contents: read`:**
  only after verifying what `release-promote-to-environment@v1` actually
  needs - tightening blindly risks breaking a promotion mid-release.
- **Digest-pin the Dockerfile base images** (`node:24-alpine`, `sdk:8.0`,
  `aspnet:8.0`): the built app image is already digest-pinned by the
  platform overlay, so base-image pins are build-reproducibility hardening,
  not a gap in what gets deployed.
- **`keyvault-env-sync.py` duplicate-key detection:** the file is a
  byte-copy of the vetted skill template; forking it for one hardening is a
  tradeoff to weigh when the first real secret arrives (until then
  `ALLOWED_KEYS` is empty and every push is refused anyway).

## 2026-12-02 - `Weather__NwsUserAgent` contact set (user-confirmed)

The base manifest's `TODO(confirm-contact)` placeholder address is replaced
with `dmyers@ashleyfurniture.com` - the user's confirmed choice for the
contactable identity NWS asks the User-Agent to carry (the 2026-12-01 P6M
Phase 2 entry marked the replacement as required before the first deploy).
The UA string's `contact:` structure is unchanged; the README's org-side
checklist item moves to resolved and the config-keys bullet states the
value. `kubectl kustomize` renders verified clean for dev/stg/prd after the
edit.

## 2026-12-02 - Repo landing: personal account first, org transfer to follow

The deployment repo exists at `danscottmyers/gts-portal` (the user's
personal GitHub account) rather than `a1p-apps/gts-portal` — the org repo
was not yet creatable when the push was ready, and the user designated the
personal repo as the landing point. Consequences, stated plainly:

- `ci.yml` quality gates run unchanged — they need no org context.
- `build.yaml`'s version cut and image build also run, but the publish
  step will fail at the Artifactory login: org-level secrets
  (`P6M_ARTIFACTORY_*`) do not reach personal-account repos, and secret
  values cannot be copied out of an org. The stranded `v0.1.1` tag and
  its recovery (delete the tag, re-run) are documented in the README.
- The digest dispatch cannot run until the repo sits in `a1p-apps` with
  the platform-team secrets and `.platform` onboarding in place.

Plan: when the platform team creates (or grants) the org repo, this
repository transfers into `a1p-apps` (GitHub transfer; the old URL
redirects) or the same history is re-pushed there; the org-level secrets
and variables then take over and the first real image publish + dispatch
proceeds. The local repo's `origin` points at the personal repo until
then.

## 2026-12-02 - CI run 1 verdict: backend green in the cloud, two red causes identified

The first push triggered both workflows. Verdicts, job by job:

- **`ci.yml` backend job: green end to end** on the hosted runner - restore,
  Release build with warnings-as-errors, all 212 non-Docker tests, the
  coverage floors (80/75/80), and coverage upload. **The 5 Docker-gated
  real-Postgres tests also ran and passed in their own CI job** (Testcontainers
  on a hosted runner). The suite we built works in CI exactly as designed.
- **`ci.yml` frontend job: red at `npm ci`** (~3s) - `ARTIFACTORY_NPM_TOKEN`
  is a repo secret that does not exist on a personal-account repo, so the
  composed `.npmrc` carries an empty authToken and the Ashley npm feed 401s
  instantly. This is the org dependency, not a code defect. Nothing to fix in
  the repo: the repo secret is added at org onboarding (or at transfer).
- **`build.yaml`: red at Cut Version** (~1s) - and notably,
  `p6m-actions/token-exchange@v2` SUCCEEDED even outside the org (still worth
  confirming with the platform team what it grants). The version cut failed
  because a hosted runner has no git identity: `git commit` exits instantly
  with "Author identity unknown". Real bug, ours, in the adapted step - the
  template's original ran under a tool that handled identity itself. Fixed in
  this commit by configuring the standard `github-actions[bot]` identity at
  the top of the step.
- No version tag was stranded by run 1 (it failed before the cut). Run 2
  (triggered by this fix) is EXPECTED to cut and strand `v0.1.1`: the build
  job will complete (version cut now works), then the image job fails at the
  npm feed for the same missing-token reason. The stranded tag is harmless on
  a personal repo and the recovery (delete tag, re-run) is in the README -
  after the org transfer, org secrets make the whole tail green.

## 2026-12-02 - CI run 2: the version cut ran, and minted a malformed `v0.1.1.1`

The git-identity fix worked - Cut Version executed. But the semver math
used `${version%.*}` for the major component, which strips only the LAST
dot-segment: on `0.1.0` that made major = `0.1`, and the patch bump produced
`0.1.1.1`. The tag `v0.1.1.1` was pushed to the remote (stranded, malformed)
along with the bump commit. Fixes in this commit: `%%.*` (strip the LONGEST
match, i.e. everything after the first component), an X.Y.Z guard that fails
the step loudly on any non-three-component VERSION, the remote tag deleted,
and the remote `VERSION` reset to `0.1.0` so the next run cuts a clean
`v0.1.1`. The run's remaining red was the image job at the npm feed - the
org-credential gap, as predicted; the version machinery itself is now sound.
