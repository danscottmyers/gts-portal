import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { usePermissions, type PortalRole } from '../lib/permissions';
import { useAuth } from './AuthProvider';

/**
 * UX-level route guard for sub-apps (design §6 — the BACKEND re-checks
 * every call; this only shapes what the user sees).
 *
 * Render states:
 *   1. loading            — skeleton while auth resolves / /me is in flight
 *   2. unauthenticated    — sign-in overlay (auth resolved with no session;
 *                           no /me fetch ever fired)
 *   3. children           — access granted
 *   4. ads-auth-overlay   — a 401 from /me (mid-session renewal failure),
 *                           another error (retry), or denied (below the
 *                           required role)
 */

interface PermissionGuardProps {
  /** Sub-app key from the registry (e.g. 'weather'). */
  subAppKey: string;
  /** Minimum role required. Default 'viewer'. */
  minimum?: PortalRole;
  /** Optional replacement for the default loading skeleton. */
  loadingFallback?: ReactNode;
  children: ReactNode;
}

export function PermissionGuard({
  subAppKey,
  minimum = 'viewer',
  loadingFallback,
  children,
}: PermissionGuardProps) {
  const auth = useAuth();
  const { loading, unauthenticated, error, can, reload } = usePermissions();

  if (loading) return <>{loadingFallback ?? <GuardSkeleton />}</>;

  if (unauthenticated) {
    // Auth resolved and there is no session: ask for sign-in. No /me fetch
    // has fired (the provider gates it), so this is not an error state.
    return (
      <AdsAuthOverlay
        title="Sign in required"
        message="You need to sign in to access this page."
        actions={
          <button
            type="button"
            className="ads-btn ads-btn--primary"
            onClick={() => void auth.signinRedirect()}
          >
            Sign in
          </button>
        }
      />
    );
  }

  if (error) {
    const authRequired = error.code === 'AUTH_UNAUTHENTICATED' || error.status === 401;
    return (
      <AdsAuthOverlay
        title={authRequired ? 'Sign in required' : 'Something went wrong'}
        message={
          authRequired
            ? 'Your session has expired or you are not signed in.'
            : 'We could not check your access. Check your connection and try again.'
        }
        actions={
          authRequired ? (
            <button
              type="button"
              className="ads-btn ads-btn--primary"
              onClick={() => void auth.signinRedirect()}
            >
              Sign in
            </button>
          ) : (
            <>
              <button type="button" className="ads-btn ads-btn--secondary" onClick={reload}>
                Try again
              </button>
              <Link className="ads-btn ads-btn--tertiary" to="/">
                Back to home
              </Link>
            </>
          )
        }
      />
    );
  }

  if (!can(subAppKey, minimum)) {
    return (
      <AdsAuthOverlay
        title="Access restricted"
        message="You don't have permission to access this."
        actions={
          <Link className="ads-btn ads-btn--secondary" to="/">
            Back to home
          </Link>
        }
      />
    );
  }

  return <>{children}</>;
}

/** The guard's overlay surface (title/message/actions on the ads-auth-overlay
    block). Exported for the portal shell, which renders the same sign-in
    overlay for the whole portal when auth resolves unauthenticated. */
export function AdsAuthOverlay({
  title,
  message,
  actions,
}: {
  title: string;
  message: string;
  actions: ReactNode;
}) {
  return (
    <div className="ads-auth-overlay">
      <div className="ads-auth-overlay__content">
        <h1 className="ads-auth-overlay__title">{title}</h1>
        <p className="ads-auth-overlay__message">{message}</p>
        <div className="ads-auth-overlay__actions">{actions}</div>
      </div>
    </div>
  );
}

function GuardSkeleton() {
  return (
    <div aria-busy="true" role="status" data-testid="guard-loading">
      <span className="ads-visually-hidden">Checking access…</span>
      <div className="ads-skeleton ads-skeleton--text" />
      <div className="ads-skeleton ads-skeleton--text" />
      <div className="ads-skeleton ads-skeleton--text" />
    </div>
  );
}
