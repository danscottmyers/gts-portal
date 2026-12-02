import { useEffect, useMemo, useState, type ReactNode } from 'react';
import type { SigninRedirectArgs, User, UserManager } from 'oidc-client-ts';
import {
  AuthProvider as OidcAuthProvider,
  useAuth as useOidcAuth,
  type AuthContextProps,
} from 'react-oidc-context';
import { createUserManager, loadOidcConfig } from '../lib/oidc';
import { setTokenProvider } from '../lib/api';

/**
 * Ashley-named auth surface over react-oidc-context.
 *
 * `@ashley/auth-react` does not resolve in the reachable feeds (checked
 * 2026-11-16, see docs/decision-log-addendum.md), so per the plan we build
 * the same surface over react-oidc-context with EXACTLY the Ashley names —
 * `AuthProvider`, `useAuth` — plus the permissions layer
 * (lib/permissions.tsx, app/PermissionGuard.tsx). A later package swap
 * then touches only this file's internals, not call sites.
 *
 * Runtime configuration (P6M deployment standard: one image digest serves
 * every environment): the provider RESOLVES the OIDC config before the OIDC
 * context exists — `loadOidcConfig()` fetches the public `/api/v1/config`
 * endpoint (relative, so it works through the dev proxy AND merged-serve
 * mode), falling back to `VITE_*` env values only when the endpoint is
 * unreachable. Until the config lands the children are NOT mounted and a
 * skeleton boot state shows instead; a boot with neither source fails loudly
 * into the error surface rather than attempting a sign-in against nothing.
 */

/**
 * Runs after the provider's automatic signinCallback (it fires whenever the
 * URL carries OIDC auth params — no per-route call needed). Navigates back
 * to the page the user started from, which signinRedirect captures in the
 * OIDC `state` (see useAuth below). A missing user means the silent-renew
 * iframe: it must NEVER navigate.
 */
async function handleSigninCallback(user: User | undefined): Promise<void> {
  if (!user) return;
  const state = user.state as { url?: string } | null | undefined;
  window.location.replace(typeof state?.url === 'string' ? state.url : '/');
}

type OidcBootState =
  | { phase: 'loading' }
  | { phase: 'error' }
  | { phase: 'ready'; userManager: UserManager };

export function AuthProvider({ children }: { children: ReactNode }) {
  const [boot, setBoot] = useState<OidcBootState>({ phase: 'loading' });

  useEffect(() => {
    // StrictMode double-mounts effects in dev: the `active` flag keeps the
    // abandoned first run from setting state (its manager is discarded).
    let active = true;
    loadOidcConfig()
      .then((config) => {
        if (active) setBoot({ phase: 'ready', userManager: createUserManager(config) });
      })
      .catch(() => {
        if (active) setBoot({ phase: 'error' });
      });
    return () => {
      active = false;
    };
  }, []);

  if (boot.phase === 'loading') {
    return <OidcBootLoading />;
  }
  if (boot.phase === 'error') {
    return <OidcBootError />;
  }

  return (
    <OidcAuthProvider userManager={boot.userManager} onSigninCallback={handleSigninCallback}>
      <ApiAuthBridge />
      {children}
    </OidcAuthProvider>
  );
}

/** Boot skeleton shown while /api/v1/config resolves (or the env fallback
    decides). Same a11y pattern as the guard's loading state: the status
    region is a CHILD of the <main> landmark (a role attribute on the main
    would replace its implicit landmark role). */
function OidcBootLoading() {
  return (
    <main data-testid="oidc-boot-loading">
      <div role="status" aria-busy="true">
        <span className="ads-visually-hidden">Loading the portal…</span>
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
      </div>
    </main>
  );
}

/** Reached only when the runtime config endpoint is unreachable AND no
    VITE_* fallback exists — a broken deployment or a misconfigured dev
    environment. The portal cannot start a sign-in without its authority, so
    this replaces the app instead of rendering it against nothing. */
function OidcBootError() {
  return (
    <main className="ads-container">
      <div className="ads-error-boundary">
        <h1 className="ads-error-boundary__title">The portal isn't available right now</h1>
        <p className="ads-error-boundary__message">
          The portal could not load its configuration. Try again — if it keeps
          happening, check back later.
        </p>
        <div className="ads-error-boundary__actions">
          <button type="button" className="ads-btn ads-btn--primary" onClick={() => window.location.reload()}>
            Try again
          </button>
        </div>
      </div>
    </main>
  );
}

/** Exposes the OIDC access token to lib/api without a static import cycle:
    api.ts stays auth-agnostic, this bridge feeds it the current token. */
function ApiAuthBridge() {
  const auth = useOidcAuth();
  useEffect(() => {
    setTokenProvider(() => auth.user?.access_token);
    return () => setTokenProvider(null);
  }, [auth]);
  return null;
}

/**
 * Ashley hook for the OIDC auth state and methods
 * (isAuthenticated, user, signinRedirect, signout, events, ...).
 *
 * signinRedirect is wrapped to capture the current page in the OIDC state,
 * because oidc-client-ts v3 no longer records the originating URL itself —
 * handleSigninCallback sends the user back to it after the round-trip.
 */
export function useAuth(): AuthContextProps {
  const auth = useOidcAuth();
  return useMemo(
    () => ({
      ...auth,
      signinRedirect: (args?: SigninRedirectArgs) =>
        auth.signinRedirect({ state: { url: window.location.href }, ...args }),
    }),
    [auth],
  );
}
