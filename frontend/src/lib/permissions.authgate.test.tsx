import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { ReactNode } from 'react';
import type { AuthContextProps } from 'react-oidc-context';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { setTokenProvider } from './api';
import {
  PermissionsProvider,
  resetPermissionsCache,
  usePermissions,
  type MeResponse,
} from './permissions';
import { PermissionGuard } from '../app/PermissionGuard';
import { useAuth } from '../app/AuthProvider';

/**
 * Regression tests for the boot race (spec review, must-fix).
 *
 * Only the auth surface is mocked — `lib/api` is REAL here so the test can
 * observe the actual Authorization header on the wire. The old bug fired an
 * UNauthorized `/me` at mount (before the OIDC user resolved), got a 401 and
 * cached AUTH_UNAUTHENTICATED forever; these tests pin the gated behavior.
 */
vi.mock('../app/AuthProvider', () => ({
  AuthProvider: ({ children }: { children: ReactNode }) => <>{children}</>,
  useAuth: vi.fn(),
}));

/** Test stub of the auth context: only the members the portal consumes. */
function makeAuth(
  overrides: Partial<Pick<AuthContextProps, 'isLoading' | 'isAuthenticated'>> = {},
): AuthContextProps {
  return {
    isLoading: true,
    isAuthenticated: false,
    signinRedirect: vi.fn(),
    ...overrides,
  } as unknown as AuthContextProps;
}

const useAuthMock = vi.mocked(useAuth);
const fetchMock = vi.fn();

beforeEach(() => {
  vi.stubGlobal('fetch', fetchMock);
  setTokenProvider(() => 'authgate-token');
  resetPermissionsCache();
  useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: true }));
});

afterEach(() => {
  vi.unstubAllGlobals();
  fetchMock.mockReset();
  setTokenProvider(null);
  useAuthMock.mockReset();
  resetPermissionsCache();
});

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

const me = (username: string, role: 'viewer' | 'contributor' | 'admin'): MeResponse => ({
  sub: 'user-sub-1',
  preferredUsername: username,
  isPortalAdmin: false,
  roles: [{ subAppKey: 'weather', role }],
});

function Probe() {
  const { loading, unauthenticated, error, me: meValue, roles } = usePermissions();
  return (
    <div>
      <div data-testid="loading">{String(loading)}</div>
      <div data-testid="unauthenticated">{String(unauthenticated)}</div>
      <div data-testid="error">{error ? error.code : 'none'}</div>
      <div data-testid="me">{meValue ? (meValue.preferredUsername ?? '(no username)') : 'none'}</div>
      <div data-testid="roles">
        {[...roles.entries()].map(([key, role]) => `${key}:${role}`).join(',')}
      </div>
    </div>
  );
}

const tree = () => (
  // Fresh element each call: React bails out of re-rendering when rerender
  // receives the identical element reference, which would hide the changed
  // auth mock from the provider.
  <MemoryRouter>
    <PermissionsProvider>
      <Probe />
    </PermissionsProvider>
  </MemoryRouter>
);

describe('permissions fetch gating (boot race)', () => {
  it('fires NO fetch while auth is loading, then exactly ONE authorized fetch once it resolves — with no cached 401', async () => {
    // Simulate the production race: the auth context is still isLoading on
    // the mount commit; INITIALISED (with the user) lands a render later.
    useAuthMock.mockReturnValue(makeAuth({ isLoading: true, isAuthenticated: false }));
    fetchMock.mockImplementation(() => jsonResponse(200, { data: me('dmyers', 'viewer'), meta: {} }));

    const view = render(tree());

    expect(screen.getByTestId('loading')).toHaveTextContent('true');
    expect(fetchMock).not.toHaveBeenCalled();
    expect(screen.getByTestId('error')).toHaveTextContent('none');

    // Auth resolves: isLoading flips false with the user present.
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: true }));
    view.rerender(tree());

    expect(await screen.findByTestId('me')).toHaveTextContent('dmyers');
    expect(screen.getByTestId('loading')).toHaveTextContent('false');
    expect(screen.getByTestId('unauthenticated')).toHaveTextContent('false');

    // Exactly one fetch, and it carried the bearer token on the wire.
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0][0]).toBe('/api/v1/me');
    const headers = new Headers(fetchMock.mock.calls[0][1].headers);
    expect(headers.get('Authorization')).toBe('Bearer authgate-token');

    // The old bug cached AUTH_UNAUTHENTICATED from the boot race — never again.
    expect(screen.getByTestId('error')).toHaveTextContent('none');
  });

  it('stays loading (no fetch, no error) for as long as auth is unresolved', () => {
    useAuthMock.mockReturnValue(makeAuth({ isLoading: true, isAuthenticated: false }));

    render(tree());

    expect(screen.getByTestId('loading')).toHaveTextContent('true');
    expect(screen.getByTestId('unauthenticated')).toHaveTextContent('false');
    expect(screen.getByTestId('error')).toHaveTextContent('none');
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('unauthenticated boot: zero fetches; the guard shows the sign-in overlay, not an error', () => {
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: false }));

    render(
      <MemoryRouter>
        <PermissionsProvider>
          <PermissionGuard subAppKey="weather">
            <p>Protected content</p>
          </PermissionGuard>
          <Probe />
        </PermissionsProvider>
      </MemoryRouter>,
    );

    expect(fetchMock).not.toHaveBeenCalled();
    expect(screen.getByText('Sign in required')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByText('Protected content')).not.toBeInTheDocument();

    // The probe underneath the guard confirms the explicit state shape.
    expect(screen.getByTestId('unauthenticated')).toHaveTextContent('true');
    expect(screen.getByTestId('loading')).toHaveTextContent('false');
    expect(screen.getByTestId('error')).toHaveTextContent('none');
  });

  it('sign-out drops the cached /me — the next sign-in refetches (no cross-session leak)', async () => {
    fetchMock
      .mockImplementationOnce(() => jsonResponse(200, { data: me('alice', 'viewer'), meta: {} }))
      .mockImplementationOnce(() => jsonResponse(200, { data: me('bob', 'admin'), meta: {} }));

    const view = render(tree()); // authed by default

    expect(await screen.findByTestId('me')).toHaveTextContent('alice');
    expect(screen.getByTestId('roles')).toHaveTextContent('weather:viewer');
    expect(fetchMock).toHaveBeenCalledTimes(1);

    // Sign out: explicit unauthenticated state, cached /me masked and dropped.
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: false }));
    view.rerender(tree());
    expect(screen.getByTestId('unauthenticated')).toHaveTextContent('true');
    expect(screen.getByTestId('me')).toHaveTextContent('none');
    expect(fetchMock).toHaveBeenCalledTimes(1); // nothing fetches while signed out

    // Sign in as a DIFFERENT user: the stale alice data must not come back.
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: true }));
    view.rerender(tree());
    expect(await screen.findByTestId('me')).toHaveTextContent('bob');
    expect(screen.getByTestId('roles')).toHaveTextContent('weather:admin');
    expect(fetchMock).toHaveBeenCalledTimes(2);
    const headers = new Headers(fetchMock.mock.calls[1][1].headers);
    expect(headers.get('Authorization')).toBe('Bearer authgate-token');
  });
});
