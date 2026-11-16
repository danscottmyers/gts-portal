import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { usePermissions, type PortalRole } from '../lib/permissions';
import { useAuth } from './AuthProvider';

/**
 * UX-level route guard for sub-apps (design §6 — the BACKEND re-checks
 * every call; this only shapes what the user sees).
 *
 * Three render states:
 *   1. loading       — skeleton while /me resolves
 *   2. children      — access granted
 *   3. ads-auth-overlay — 401 (sign-in prompt), hard error (retry), or
 *                         denied (below the required role)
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
  const { loading, error, can, reload } = usePermissions();

  if (loading) return <>{loadingFallback ?? <GuardSkeleton />}</>;

  if (error) {
    const unauthenticated = error.code === 'AUTH_UNAUTHENTICATED' || error.status === 401;
    return (
      <AdsAuthOverlay
        title={unauthenticated ? 'Sign in required' : 'Something went wrong'}
        message={
          unauthenticated
            ? 'Your session has expired or you are not signed in.'
            : 'We could not check your access. Check your connection and try again.'
        }
        actions={
          unauthenticated ? (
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

function AdsAuthOverlay({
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
