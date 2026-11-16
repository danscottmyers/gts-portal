# GTS Portal — frontend

React SPA (Vite + TypeScript) for the GTS Portal. See
[`docs/design.md`](../docs/design.md) for the approved design and
[`docs/decision-log-addendum.md`](../docs/decision-log-addendum.md) for
implementation decisions.

## Stack

- Vite + React + TypeScript (`react-ts` template, strict mode)
- `react-router-dom` — routing
- `react-oidc-context` + `oidc-client-ts` — Keycloak OIDC (PKCE, redirect flow)
- `vitest` + `@testing-library/*` — unit/component tests (jsdom)
- `src/styles/ads.css` — Ashley design system (`ads-*` classes), local
  faithful implementation of the documented specs

## Commands

```bash
npm install        # once
npm run dev        # dev server on :5173, proxies /api -> http://localhost:5000
npm run build      # tsc -b + vite build (production bundle in dist/)
npm run test       # vitest run (all unit/component tests)
npm run lint       # oxlint
```

## Layout

```
src/
├── app/        # AuthProvider, PermissionGuard, router skeleton
├── lib/        # api client (envelope unwrap), OIDC config, permissions
├── styles/     # ads.css — design tokens + ads-* components
└── test/       # vitest setup
```

## Environment

`VITE_OIDC_AUTHORITY` / `VITE_OIDC_CLIENT_ID` — committed in
`.env.development` for local development (no secrets). Production values are
build-time env on the platform.
