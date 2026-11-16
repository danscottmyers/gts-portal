import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { ApiError, apiFetch } from './api';

/**
 * Portal permissions — a single `GET /v1/me` fetch shared app-wide.
 *
 * The backend is the source of truth for authorization (design §6): this
 * context mirrors what `/me` returned for UX only (nav hiding, route
 * guards). Role hierarchy per sub-app: admin ⊃ contributor ⊃ viewer.
 */

export type PortalRole = 'viewer' | 'contributor' | 'admin';

const ROLE_RANK: Record<PortalRole, number> = {
  viewer: 1,
  contributor: 2,
  admin: 3,
};

/** Wire shape of GET /api/v1/me (Task 6). */
export interface MeResponse {
  sub: string;
  preferredUsername: string;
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
  /** True until the first /me response (or failure) arrives. */
  loading: boolean;
  error: ApiError | null;
  me: MeResponse | null;
  isPortalAdmin: boolean;
  /** sub-app key -> effective role. */
  roles: ReadonlyMap<string, PortalRole>;
  can: (subAppKey: string, minimum: PortalRole) => boolean;
  /** Drops the cached /me and fetches again (e.g. after a role change). */
  reload: () => void;
}

// Module-level cache: the fetch happens ONCE per page load, even when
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
    Used by the provider's reload() and by tests. */
export function resetPermissionsCache(): void {
  meCache = null;
}

interface PermissionsSnapshot {
  me: MeResponse | null;
  error: ApiError | null;
}

const PermissionsContext = createContext<PermissionsValue | null>(null);

/** Non-ApiError throws still need the typed surface the guards switch on. */
function toApiError(cause: unknown): ApiError {
  return cause instanceof ApiError
    ? cause
    : new ApiError({
        status: 0,
        code: 'UNKNOWN',
        message: 'Something went wrong on our end. Please try again.',
        cause,
      });
}

export function PermissionsProvider({ children }: { children: ReactNode }) {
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
    return {
      loading,
      error: snapshot?.error ?? null,
      me,
      isPortalAdmin,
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
