import type { PortalRole } from '../lib/permissions';

/**
 * Front-end registry of the portal's sub-apps — UI metadata only.
 *
 * The BACKEND remains the source of truth for authorization (design §6):
 * every route is re-guarded (PermissionGuard) and every API call is
 * re-checked server-side; the Home listing comes from GET /api/v1/subapps.
 * This registry only shapes what the UI shows (nav entries, card icons and
 * routes) and must stay in sync with the backend's sub-app registry
 * (Portal.Core SeedData/SubAppRegistry). Tasks 12/13 build their screens
 * on these entries — keep the shape stable.
 */

/** Display text for the wire roles (badge labels). */
export const ROLE_LABELS: Record<PortalRole, string> = {
  viewer: 'Viewer',
  contributor: 'Contributor',
  admin: 'Admin',
};

export interface SubAppEntry {
  /** Stable sub-app key — matches the backend registry and wire payloads. */
  key: string;
  /** Display name in the nav and on the Home card. */
  name: string;
  /** Text glyph shown in the nav and on the Home card (no icon library —
      one glyph per entry, consistent between the two surfaces). */
  icon: string;
  /** SPA route the sub-app lives at. */
  route: string;
  /** Minimum role the nav link and the route guard require. */
  minimumPermission: PortalRole;
}

export const SUB_APP_REGISTRY: readonly SubAppEntry[] = [
  {
    key: 'weather',
    name: 'Weather',
    icon: '⛅',
    route: '/weather',
    minimumPermission: 'viewer',
  },
  {
    key: 'role-admin',
    name: 'Role Admin',
    icon: '🛡️',
    route: '/role-admin',
    minimumPermission: 'admin',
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
