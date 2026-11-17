import type { PermissionsValue, PortalRole } from '../lib/permissions';

/**
 * Front-end registry of the portal's screens — UI metadata only.
 *
 * The BACKEND remains the source of truth for authorization (design §6):
 * every route is re-guarded (PermissionGuard) and every API call is
 * re-checked server-side; the Home listing comes from GET /api/v1/subapps.
 * This registry only shapes what the UI shows (nav entries, card icons and
 * routes) and must stay in sync with the backend's sub-app registry
 * (Portal.Core SeedData/SubAppRegistry) for entries that ARE sub-apps.
 * Tasks 12/13 build their screens on these entries — keep the shape stable.
 *
 * `role-admin` is a PORTAL-LEVEL screen key: it has NO row in the backend
 * sub-app registry (there is nothing to grant a role ON), so a `/me` or
 * `/subapps` payload never contains it. Its access rule is "administers at
 * least one sub-app" (guard kind 'adminOfAny'). Do NOT "fix" that key
 * mismatch by adding a backend sub-app row for it.
 */

/** Display text for the wire roles (badge labels). */
export const ROLE_LABELS: Record<PortalRole, string> = {
  viewer: 'Viewer',
  contributor: 'Contributor',
  admin: 'Admin',
};

/** How an entry guards its route and filters its nav link (UX only):
 *   - `minimum`   — the user needs AT LEAST `minimum` on THIS sub-app key.
 *   - `adminOfAny`— the user is a portal admin OR holds 'admin' on ANY
 *                   sub-app (the Role Admin screen's own picker then scopes
 *                   to the sub-apps they administer — see the decision log).
 */
export type SubAppGuardRule =
  | { kind: 'minimum'; minimum: PortalRole }
  | { kind: 'adminOfAny' };

export interface SubAppEntry {
  /** Stable key — matches the backend registry for sub-app entries. */
  key: string;
  /** Display name in the nav and on the Home card. */
  name: string;
  /** Text glyph shown in the nav and on the Home card (no icon library —
      one glyph per entry, consistent between the two surfaces). */
  icon: string;
  /** SPA route the screen lives at. */
  route: string;
  /** Route-guard rule (see {@link SubAppGuardRule}). */
  guard: SubAppGuardRule;
}

export const SUB_APP_REGISTRY: readonly SubAppEntry[] = [
  {
    key: 'weather',
    name: 'Weather',
    icon: '⛅',
    route: '/weather',
    guard: { kind: 'minimum', minimum: 'viewer' },
  },
  {
    // Portal-level screen — no backend sub-app row (see the module doc);
    // access = portal admin OR admin of any sub-app.
    key: 'role-admin',
    name: 'Role Admin',
    icon: '🛡️',
    route: '/role-admin',
    guard: { kind: 'adminOfAny' },
  },
];

const REGISTRY_BY_KEY: ReadonlyMap<string, SubAppEntry> = new Map(
  SUB_APP_REGISTRY.map((entry) => [entry.key, entry]),
);

/** Registry entry for a key, or undefined when the key is not registered
    (the Home grid falls back to the backend's wire fields in that case). */
export function findRegistryEntry(key: string): SubAppEntry | undefined {
  return REGISTRY_BY_KEY.get(key);
}

/** Registry entry for a key that MUST exist — module-scope lookups throw at
    import time on a typo, the same loud-guard posture as lib/oidc.ts. */
export function requireRegistryEntry(key: string): SubAppEntry {
  const entry = REGISTRY_BY_KEY.get(key);
  if (!entry) {
    throw new Error(`Sub-app key "${key}" is not in the frontend registry.`);
  }
  return entry;
}

/** Whether the CURRENT user may see/use this entry — drives both the nav
    link filter (shell) and the route guard wiring (routes.tsx). UX only;
    the backend re-checks everything (design §6). */
export function canAccessEntry(
  entry: SubAppEntry,
  permissions: Pick<PermissionsValue, 'can' | 'isAdminOfAny'>,
): boolean {
  if (entry.guard.kind === 'adminOfAny') return permissions.isAdminOfAny;
  return permissions.can(entry.key, entry.guard.minimum);
}
