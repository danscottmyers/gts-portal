import { UserManager, WebStorageStateStore } from 'oidc-client-ts';

/**
 * OIDC configuration for the portal SPA (Keycloak, PKCE).
 *
 * Values come from Vite env vars — `frontend/.env.development` locally,
 * build-time env on P6M. Never hardcoded (design doc §11).
 */
const authority = import.meta.env.VITE_OIDC_AUTHORITY;
const clientId = import.meta.env.VITE_OIDC_CLIENT_ID;

if (!authority || !clientId) {
  // Fail loudly at startup rather than discovering the misconfiguration
  // at first sign-in — mirrors the backend's loud-guard posture.
  throw new Error(
    'OIDC configuration missing: set VITE_OIDC_AUTHORITY and VITE_OIDC_CLIENT_ID.',
  );
}

const origin = window.location.origin;

export const userManagerSettings = {
  authority,
  client_id: clientId,
  /** Handled by the /callback route (app/OidcCallback.tsx). */
  redirect_uri: `${origin}/callback`,
  /** Silent renew runs in a hidden iframe against the same /callback route. */
  silent_redirect_uri: `${origin}/callback`,
  post_logout_redirect_uri: origin,
  /** Authorization-code flow; PKCE with S256 is enforced by oidc-client-ts
      for code flow (disablePKCE stays false). Sign-in uses redirects, not
      popups — signinRedirect() is the only entry point we call. */
  response_type: 'code',
  scope: 'openid profile email',
  /** Session-scoped tokens: cleared when the browser session ends. */
  userStore: new WebStorageStateStore({ store: sessionStorage }),
  /** Renew the access token proactively; a 401 from the API then means
      genuinely unauthenticated and is surfaced to the guards (lib/api.ts). */
  automaticSilentRenew: true,
} as const;

export const userManager = new UserManager(userManagerSettings);
