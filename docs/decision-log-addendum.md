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
