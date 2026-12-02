import { UserManager, WebStorageStateStore } from 'oidc-client-ts';

/**
 * OIDC configuration for the portal SPA (Keycloak, PKCE).
 *
 * The P6M deployment standard serves every environment from ONE image
 * digest, so NOTHING environment-specific may be baked at build time. The
 * authority and client id therefore arrive at RUNTIME from the public
 * `GET /api/v1/config` endpoint (relative — resolves against whatever serves
 * the page: the Vite dev proxy in `npm run dev`, the API itself in
 * merged-serve mode).
 *
 * Precedence (decision log, 2026-12-01): the runtime endpoint WINS;
 * `VITE_OIDC_*` env values are the FALLBACK used only when the endpoint is
 * unreachable or malformed (dev API down, `vite preview` without the API,
 * unit tests). When neither is available the boot fails loudly — mirrors
 * the backend's loud-guard posture. `.env.development` stays committed for
 * local dev, but a production build no longer REQUIRES the values.
 */

/** The resolved OIDC configuration the UserManager is built from. */
export interface OidcConfig {
  authority: string;
  clientId: string;
}

/** Wire shape of GET /api/v1/config's envelope (data payload only matters). */
interface PortalConfigEnvelope {
  data?: { authority?: string; clientId?: string };
  error?: { code: string; message: string };
}

const CONFIG_PATH = '/api/v1/config';

/** The dev-override/fallback values from build-time env, or null. */
function envConfig(): OidcConfig | null {
  const authority = import.meta.env.VITE_OIDC_AUTHORITY;
  const clientId = import.meta.env.VITE_OIDC_CLIENT_ID;
  return authority && clientId ? { authority, clientId } : null;
}

/**
 * Fetches the runtime OIDC config. Kept on a raw `fetch` (not lib/api's
 * apiFetch): this runs BEFORE auth exists — no token provider is wired yet —
 * and the loader must stay independent of the api module so the boot seam is
 * testable with a bare fetch mock.
 */
export async function fetchRuntimeOidcConfig(): Promise<OidcConfig> {
  const response = await fetch(CONFIG_PATH);
  if (!response.ok) {
    throw new Error(`${CONFIG_PATH} answered ${response.status}.`);
  }

  const body = (await response.json()) as PortalConfigEnvelope;
  if (!body.data?.authority || !body.data?.clientId) {
    throw new Error(`${CONFIG_PATH} returned no authority/clientId.`);
  }

  return { authority: body.data.authority, clientId: body.data.clientId };
}

/**
 * Resolves the OIDC configuration at boot: runtime endpoint first, the
 * `VITE_*` env fallback second, and a loud failure when neither exists.
 */
export async function loadOidcConfig(): Promise<OidcConfig> {
  try {
    return await fetchRuntimeOidcConfig();
  } catch {
    // Endpoint unreachable or malformed — the env fallback decides.
    const fallback = envConfig();
    if (!fallback) {
      throw new Error(
        'OIDC configuration missing: /api/v1/config is unreachable and ' +
          'VITE_OIDC_AUTHORITY / VITE_OIDC_CLIENT_ID are not set.',
      );
    }
    return fallback;
  }
}

/** The UserManager settings, parameterized by the resolved config. The
    non-config settings are pinned by oidc.test.ts — keep them and the tests
    in step. */
export function createUserManagerSettings(config: OidcConfig) {
  const origin = window.location.origin;

  return {
    authority: config.authority,
    client_id: config.clientId,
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
}

/** Builds the redirect-only PKCE code-flow UserManager from resolved config. */
export function createUserManager(config: OidcConfig): UserManager {
  return new UserManager(createUserManagerSettings(config));
}
