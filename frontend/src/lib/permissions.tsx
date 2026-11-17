import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { ApiError, apiFetch, toApiError } from './api';
import { useAuth } from '../app/AuthProvider';

/**
 * Portal permissions — a single `GET /v1/me` fetch shared app-wide, gated on
 * OIDC readiness.
 *
 * The backend is the source of truth for authorization (design §6): this
 * context mirrors what `/me` returned for UX only (nav hiding, route
 * guards). Role hierarchy per sub-app: admin ⊃ contributor ⊃ viewer.
 *
 * Auth gating (do NOT remove — this is a reviewed fix): `useAuth()`'s user
 * populates asynchronously (react-oidc-context dispatches INITIALISED only
 * after `getUser()` resolves, which is always AFTER React's synchronous
 * mount-effect flush). An unconditional mount-time `/me` fetch therefore
 * fires WITHOUT a bearer token, gets a 401, and poisons the cached state —
 * signed-in users would see "Sign in required". The provider instead runs
 * in three phases:
 *
 *   1. `auth.isLoading`            → loading; NO fetch.
 *   2. resolved && !authenticated  → explicit `unauthenticated` state; NO
 *                                    fetch, NO error, and the cached /me is
 *                                    DROPPED (the next sign-in may be a
 *                                    different user).
 *   3. resolved && authenticated   → PermissionsCore mounts and fetches
 *                                    exactly once (module-level cache);
 *                                    `reload()` refetches on demand.
 *
 * Phase transitions unmount/remount PermissionsCore (distinct component
 * type), so an unauthenticated→authenticated transition always refetches
 * and stale cross-session data can never leak through. A user-loaded event
 * from a silent renew does NOT refetch — a renewed token carries the same
 * roles. Children of the provider remount across phase transitions; for a
 * portal shell that is the desired behavior (no stale UI survives
 * sign-out).
 */

export type PortalRole = 'viewer' | 'contributor' | 'admin';

const ROLE_RANK: Record<PortalRole, number> = {
  viewer: 1,
  contributor: 2,
  admin: 3,
};

/** Highest role held across the given roles, or null when there is none
    (the shell's "strongest role" badge is the one consumer). */
export function strongestRole(roles: Iterable<PortalRole>): PortalRole | null {
  let best: PortalRole | null = null;
  for (const role of roles) {
    if (best === null || ROLE_RANK[role] > ROLE_RANK[best]) best = role;
  }
  return best;
}

/** Wire shape of GET /api/v1/me (Task 6). `preferredUsername` mirrors the
    backend's `string?` — null when the preferred_username claim is absent. */
export interface MeResponse {
  sub: string;
  preferredUsername: string | null;
  isPortalAdmin: boolean;
  roles: ReadonlyArray<{ subAppKey: string; role: PortalRole }>;
}

/** True when the user holds AT LEAST `minimum` on `subAppKey`.
    Portal admins pass everything; unknown keys always deny. */
export function canAccess(
  roles: ReadonlyMap<string, PortalRole>,
  isPortalAdmin: boolean,
  subAppKey: string,
  minimum: PortalRole,
): boolean {
  if (isPortalAdmin) return true;
  const role = roles.get(subAppKey);
  return role !== undefined && ROLE_RANK[role] >= ROLE_RANK[minimum];
}

export interface PermissionsValue {
  /** True while auth is resolving or the authorized /me fetch is in flight. */
  loading: boolean;
  /** True when auth has resolved and the user is definitively NOT signed
      in: no /me fetch has been made and none is pending. */
  unauthenticated: boolean;
  error: ApiError | null;
  me: MeResponse | null;
  isPortalAdmin: boolean;
  /** True when the user is a portal admin OR administers at least one
      sub-app (any 'admin' role) — the Role Admin screen's audience. The
      backend re-checks per call; this shapes UX only. */
  isAdminOfAny: boolean;
  /** sub-app key -> effective role. */
  roles: ReadonlyMap<string, PortalRole>;
  can: (subAppKey: string, minimum: PortalRole) => boolean;
  /** Drops the cached /me and fetches again (e.g. after a role change). */
  reload: () => void;
}

// Module-level cache: the fetch happens ONCE per authed session, even when
// StrictMode remounts or several components consume the context. A failed
// attempt clears the cache so a later reload() really refetches.
let meCache: Promise<MeResponse> | null = null;

function loadMe(): Promise<MeResponse> {
  meCache ??= apiFetch<MeResponse>('/v1/me').catch((cause: unknown) => {
    meCache = null;
    throw cause;
  });
  return meCache;
}

/** Clears the module-level /me cache so the next loadMe() really refetches.
    Used by the provider (on sign-out — the next sign-in may be a different
    user) and by tests. */
export function resetPermissionsCache(): void {
  meCache = null;
}

interface PermissionsSnapshot {
  me: MeResponse | null;
  error: ApiError | null;
}

const PermissionsContext = createContext<PermissionsValue | null>(null);

function staticPermissions(
  overrides: Pick<PermissionsValue, 'loading' | 'unauthenticated'>,
): PermissionsValue {
  return {
    error: null,
    me: null,
    isPortalAdmin: false,
    isAdminOfAny: false,
    roles: new Map<string, PortalRole>(),
    can: () => false,
    reload: () => {},
    ...overrides,
  };
}

const LOADING_PERMISSIONS = staticPermissions({ loading: true, unauthenticated: false });
const UNAUTHENTICATED_PERMISSIONS = staticPermissions({ loading: false, unauthenticated: true });

export function PermissionsProvider({ children }: { children: ReactNode }) {
  const auth = useAuth();

  useEffect(() => {
    if (!auth.isLoading && !auth.isAuthenticated) {
      // Sign-out / expired session: drop any cached /me — the next sign-in
      // may be a different user. (No state writes here; the masked values
      // below already hide the data from consumers.)
      resetPermissionsCache();
    }
  }, [auth.isLoading, auth.isAuthenticated]);

  if (auth.isLoading) {
    return (
      <PermissionsContext.Provider value={LOADING_PERMISSIONS}>
        {children}
      </PermissionsContext.Provider>
    );
  }
  if (!auth.isAuthenticated) {
    return (
      <PermissionsContext.Provider value={UNAUTHENTICATED_PERMISSIONS}>
        {children}
      </PermissionsContext.Provider>
    );
  }
  // Different component type than the two static providers above, so React
  // remounts PermissionsCore (and its children) on every phase transition —
  // the unauthenticated→authenticated refetch falls out of that remount.
  return <PermissionsCore>{children}</PermissionsCore>;
}

/** The authenticated phase: fetches /me once per mount. Never mounted while
    auth is unresolved, so the fetch always carries a bearer token. */
function PermissionsCore({ children }: { children: ReactNode }) {
  // null = still loading. The effect only writes state from the promise
  // callbacks (never synchronously); reload() resets it from the event side.
  const [snapshot, setSnapshot] = useState<PermissionsSnapshot | null>(null);
  const [nonce, setNonce] = useState(0);

  useEffect(() => {
    let active = true;
    loadMe()
      .then((me) => {
        if (active) setSnapshot({ me, error: null });
      })
      .catch((cause: unknown) => {
        if (active) setSnapshot({ me: null, error: toApiError(cause) });
      });
    return () => {
      active = false;
    };
  }, [nonce]);

  const value = useMemo<PermissionsValue>(() => {
    const loading = snapshot === null;
    const me = snapshot?.me ?? null;
    const roles = new Map<string, PortalRole>(
      (me?.roles ?? []).map((role) => [role.subAppKey, role.role]),
    );
    const isPortalAdmin = me?.isPortalAdmin ?? false;
    const isAdminOfAny =
      isPortalAdmin || [...roles.values()].some((role) => role === 'admin');
    return {
      loading,
      unauthenticated: false,
      error: snapshot?.error ?? null,
      me,
      isPortalAdmin,
      isAdminOfAny,
      roles,
      can: (subAppKey: string, minimum: PortalRole) =>
        canAccess(roles, isPortalAdmin, subAppKey, minimum),
      reload: () => {
        resetPermissionsCache();
        setSnapshot(null);
        setNonce((n) => n + 1);
      },
    };
  }, [snapshot]);

  return <PermissionsContext.Provider value={value}>{children}</PermissionsContext.Provider>;
}

/** Access the portal permissions context. Throws outside the provider. */
export function usePermissions(): PermissionsValue {
  const value = useContext(PermissionsContext);
  if (!value) {
    throw new Error('usePermissions must be used within a PermissionsProvider.');
  }
  return value;
}
