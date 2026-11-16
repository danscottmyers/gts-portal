/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** Keycloak realm issuer URL (OIDC authority). Config only — never hardcoded. */
  readonly VITE_OIDC_AUTHORITY: string;
  /** OIDC client id registered for this SPA. */
  readonly VITE_OIDC_CLIENT_ID: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
