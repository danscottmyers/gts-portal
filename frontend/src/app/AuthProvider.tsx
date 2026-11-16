import { useEffect, useMemo, type ReactNode } from 'react';
import type { SigninRedirectArgs, User } from 'oidc-client-ts';
import {
  AuthProvider as OidcAuthProvider,
  useAuth as useOidcAuth,
  type AuthContextProps,
} from 'react-oidc-context';
import { userManager } from '../lib/oidc';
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

export function AuthProvider({ children }: { children: ReactNode }) {
  return (
    <OidcAuthProvider userManager={userManager} onSigninCallback={handleSigninCallback}>
      <ApiAuthBridge />
      {children}
    </OidcAuthProvider>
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
