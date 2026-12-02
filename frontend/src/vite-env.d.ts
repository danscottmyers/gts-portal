/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Keycloak realm issuer URL (OIDC authority). FALLBACK only: the runtime
      /api/v1/config endpoint wins; these build-time values keep dev (and
      test/preview bundles) working when the endpoint is unreachable. Config
      only — never hardcoded, never a secret. */
  readonly VITE_OIDC_AUTHORITY: string;
  /** OIDC client id registered for this SPA. Same fallback precedence. */
  readonly VITE_OIDC_CLIENT_ID: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
