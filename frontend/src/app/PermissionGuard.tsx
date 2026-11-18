import type { ReactNode } from 'react';
import { Link } from 'react-router-dom';
import type { ApiError } from '../lib/api';
import { usePermissions, type PortalRole } from '../lib/permissions';
import { useAuth } from './AuthProvider';

/**
 * UX-level route guard for sub-apps and portal screens (design §6 — the
 * BACKEND re-checks every call; this only shapes what the user sees).
 *
 * Two guard kinds, a discriminated props union (set one or the other):
 *   sub-app     — `subAppKey` + optional `minimum` (default 'viewer'): the
 *                 user needs at least that role on that key.
 *   `adminOfAny`— portal-level screens (Role Admin): passes portal admins
 *                 and anyone holding 'admin' on AT LEAST ONE sub-app; the
 *                 screen itself scopes its picker to what they administer.
 *
 * Render states:
 *   1. loading            — skeleton while auth resolves / /me is in flight
 *   2. unauthenticated    — sign-in overlay (auth resolved with no session;
 *                           no /me fetch ever fired)
 *   3. error              — PermissionsErrorOverlay (401 → sign-in prompt,
 *                           anything else → retry + home)
 *   4. children           — access granted
 *   5. ads-auth-overlay   — denied (below the required role, or admin of
 *                           no sub-app)
 */

interface GuardCommonProps {
  /** Optional replacement for the default loading skeleton. */
  loadingFallback?: ReactNode;
  children: ReactNode;
}

export type PermissionGuardProps = GuardCommonProps &
  (
    | {
        /** Must stay unset on the sub-app branch (discriminator). */
        adminOfAny?: undefined;
        /** Sub-app key from the registry (e.g. 'weather'). */
        subAppKey: string;
        /** Minimum role required. Default 'viewer'. */
        minimum?: PortalRole;
      }
    | {
        /** Portal-level guard: portal admin OR admin of any sub-app. */
        adminOfAny: true;
      }
  );

export function PermissionGuard(props: PermissionGuardProps) {
  const { loadingFallback, children } = props;
  const auth = useAuth();
  const { loading, unauthenticated, error, can, isAdminOfAny } = usePermissions();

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

  if (error) return <PermissionsErrorOverlay error={error} />;

  const denied =
    props.adminOfAny === true
      ? !isAdminOfAny
      : !can(props.subAppKey, props.minimum ?? 'viewer');

  if (denied) {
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

/** The /me error surface, shared by the route guard and the portal shell:
    a 401 asks for sign-in again (the token that request carried was absent,
    expired or rejected), anything else offers a permissions reload and the
    way back home. */
export function PermissionsErrorOverlay({ error }: { error: ApiError }) {
  const auth = useAuth();
  const { reload } = usePermissions();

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
  // The overlay REPLACES the page's primary content wherever it renders
  // (the shell's whole-portal sign-in gate, a guard's denial or /me
  // failure), so it is the page's main landmark — a `<main>` — and not a
  // bare div. Lighthouse's landmark-one-main audit (and screen-reader
  // users) need it; the Task 14 run measured a 96 accessibility score
  // without it.
  return (
    <main className="ads-auth-overlay">
      <div className="ads-auth-overlay__content">
        <h1 className="ads-auth-overlay__title">{title}</h1>
        <p className="ads-auth-overlay__message">{message}</p>
        <div className="ads-auth-overlay__actions">{actions}</div>
      </div>
    </main>
  );
}

function GuardSkeleton() {
  // role="status" on the <main> itself would override the landmark role
  // (a role attribute replaces implicit semantics), leaving this state
  // main-less — the status region is a child of the landmark instead.
  return (
    <main data-testid="guard-loading">
      <div role="status" aria-busy="true">
        <span className="ads-visually-hidden">Checking access…</span>
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
      </div>
    </main>
  );
}
