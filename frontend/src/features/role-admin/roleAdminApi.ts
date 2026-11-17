import { apiFetch } from '../../lib/api';
import type { PortalRole } from '../../lib/permissions';

/**
 * Wire types + fetches for role administration (Task 7 endpoints, design
 * §6/§8). Deliberately thin like homeApi/weatherApi: lib/api owns envelopes,
 * errors and auth; this only names the contract. Every call is re-checked
 * server-side (portal admin OR that sub-app's admin) — the screen never
 * re-decides authorization, it only shapes UX.
 *
 * Revocation is DELETE ONLY — the recorded contract dropped the plan's
 * PUT-null ("delete-by-null") in favor of the explicit route; a null role in
 * a PUT is a 400 VALIDATION_ERROR and must never be sent.
 */

/** One role assignment as the roles endpoints serve/accept it. `userSub`
    is ALWAYS the target user's Keycloak `sub` claim value — the grant row
    must match the token that identifies them; a username would create a
    grant that never applies. */
export interface RoleAssignmentDto {
  userSub: string;
  role: PortalRole;
}

/** The server rejects a `userSub` longer than this (400 VALIDATION_ERROR);
    the grant form mirrors the rule client-side. */
export const MAX_USER_SUB_LENGTH = 64;

export function fetchRoles(subAppKey: string): Promise<RoleAssignmentDto[]> {
  return apiFetch<RoleAssignmentDto[]>(
    `/v1/subapps/${encodeURIComponent(subAppKey)}/roles`,
  );
}

/** Upsert one assignment. The response is the upserted row AS THE SERVER
    STORES it — the screen settles its optimistic entry on this response
    (the server is authoritative). */
export function grantRole(
  subAppKey: string,
  userSub: string,
  role: PortalRole,
): Promise<RoleAssignmentDto> {
  return apiFetch<RoleAssignmentDto>(
    `/v1/subapps/${encodeURIComponent(subAppKey)}/roles`,
    {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ userSub, role }),
    },
  );
}

/** Remove one assignment. Idempotent: revoking an already-absent grant is a
    success whose envelope carries `data: null`. */
export function revokeRole(subAppKey: string, userSub: string): Promise<null> {
  return apiFetch<null>(
    `/v1/subapps/${encodeURIComponent(subAppKey)}/roles/${encodeURIComponent(userSub)}`,
    { method: 'DELETE' },
  );
}
