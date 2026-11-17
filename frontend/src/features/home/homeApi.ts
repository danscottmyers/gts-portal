import { apiFetch } from '../../lib/api';
import type { PortalRole } from '../../lib/permissions';

/**
 * Wire types + fetch for GET /api/v1/subapps — the Home "My Apps" listing
 * (Portal.Api SubAppsResponse, serialized camelCase). Deliberately thin:
 * lib/api owns envelopes, errors and auth; this only names the contract.
 *
 * `myRole` is the caller's effective role in the lowercase wire vocabulary,
 * or null when they hold no grant and the sub-app defines no default
 * (portal admins still see such rows — `isPortalAdmin` tells the SPA).
 */

export interface SubAppSummaryDto {
  key: string;
  name: string;
  icon: string | null;
  route: string;
  myRole: PortalRole | null;
}

export interface SubAppsResponseDto {
  isPortalAdmin: boolean;
  subApps: SubAppSummaryDto[];
}

export function fetchSubApps(): Promise<SubAppsResponseDto> {
  return apiFetch<SubAppsResponseDto>('/v1/subapps');
}
