/**
 * Thin fetch wrapper for the portal API.
 *
 * Every /api response uses the backend's envelope (Portal.Api):
 *   success: { data: ..., meta: {...} }
 *   error:   { error: { code, message, details? }, meta: {...} }
 *
 * `apiFetch` unwraps that envelope: callers get `data` directly on success
 * and a typed {@link ApiError} on failure. Network-level failures (offline,
 * DNS, CORS, proxy down) never produce an envelope and become
 * `NETWORK_ERROR` with status 0.
 *
 * Auth: a module-level token provider (wired by app/AuthProvider.tsx's
 * bridge) supplies the bearer token, so call sites stay auth-agnostic.
 *
 * 401 handling: `apiFetch` never retries, renews, or redirects on a 401 —
 * it throws the `AUTH_UNAUTHENTICATED` ApiError and the caller decides
 * (PermissionGuard shows the sign-in prompt; screens show a toast). This
 * keeps the fetch layer side-effect free.
 *
 * When does a wire 401 actually happen? The auth-gated PermissionsProvider
 * never fetches /me before auth resolves (the boot-time "no token yet"
 * race is gone), and `automaticSilentRenew` renews proactively. So a 401
 * means the token THIS request carried was absent, expired, or rejected —
 * in practice a mid-session silent-renew failure, a still-pending renewal
 * racing a call, or a revoked session. It is a statement about that one
 * request, not proof the whole session is dead; guards treat it as "ask
 * the user to sign in again".
 */

/** Wire shape of the API envelope (see Portal.Api EnvelopeResult). */
interface ApiEnvelope<T> {
  data?: T;
  error?: {
    code: string;
    message: string;
    details?: unknown;
  };
  meta?: {
    requestId?: string;
    timestamp?: string;
    version?: string;
  };
}

export interface ApiErrorInit {
  status: number;
  code: string;
  message: string;
  details?: unknown;
  cause?: unknown;
}

/** Typed failure from the portal API. `status` 0 means network-level. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly details?: unknown;

  constructor(init: ApiErrorInit) {
    super(init.message, { cause: init.cause });
    this.name = 'ApiError';
    this.status = init.status;
    this.code = init.code;
    this.details = init.details;
  }
}

/** Safe customer text for error responses that arrive without an envelope
    (bare proxies, HTML error pages). Mirrors the backend's wire texts. */
const FALLBACK_MESSAGES: Record<number, string> = {
  401: 'Please check your login credentials and try again.',
  403: "You don't have permission to access this.",
};

const GENERIC_ERROR_MESSAGE = 'Something went wrong on our end. Please try again.';

/** Normalizes any thrown cause into the typed ApiError surface callers
    switch on (non-ApiError throws become UNKNOWN with status 0). */
export function toApiError(cause: unknown): ApiError {
  return cause instanceof ApiError
    ? cause
    : new ApiError({
        status: 0,
        code: 'UNKNOWN',
        message: GENERIC_ERROR_MESSAGE,
        cause,
      });
}

type TokenProvider = () => string | undefined | null;

let tokenProvider: TokenProvider = () => undefined;

/** Wires auth state into {@link apiFetch}. Called by app/AuthProvider.tsx;
    passing `null` clears it (used on unmount and in tests). */
export function setTokenProvider(provider: TokenProvider | null): void {
  tokenProvider = provider ?? (() => undefined);
}

const API_BASE = '/api';

/** Callers may pass either the sub-path (`/v1/me`) or the full path
    (`/api/v1/me`); both resolve to the same request. */
function normalizePath(path: string): string {
  if (path === API_BASE || path.startsWith(`${API_BASE}/`)) return path;
  return `${API_BASE}${path.startsWith('/') ? '' : '/'}${path}`;
}

export async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  const token = tokenProvider();
  if (token) headers.set('Authorization', `Bearer ${token}`);

  let response: Response;
  try {
    response = await fetch(normalizePath(path), { ...init, headers });
  } catch (cause) {
    throw new ApiError({
      status: 0,
      code: 'NETWORK_ERROR',
      message: 'The portal could not reach the server. Check your connection and try again.',
      cause,
    });
  }

  // Parse defensively: a 500 from a reverse proxy may be HTML, not JSON.
  let body: unknown = null;
  const text = await response.text().catch(() => '');
  if (text) {
    try {
      body = JSON.parse(text) as unknown;
    } catch {
      body = null;
    }
  }

  if (!response.ok) {
    const envelope = body as ApiEnvelope<unknown> | null;
    throw new ApiError({
      status: response.status,
      code: envelope?.error?.code ?? `HTTP_${response.status}`,
      message: envelope?.error?.message ?? FALLBACK_MESSAGES[response.status] ?? GENERIC_ERROR_MESSAGE,
      details: envelope?.error?.details,
    });
  }

  if (body !== null && typeof body === 'object' && 'data' in (body as object)) {
    return (body as ApiEnvelope<T>).data as T;
  }

  // A 200 without the documented envelope is a contract violation, not data.
  throw new ApiError({
    status: response.status,
    code: 'API_CONTRACT_VIOLATION',
    message: 'The server returned an unexpected response.',
  });
}
