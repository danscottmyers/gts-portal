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
