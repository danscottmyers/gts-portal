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
