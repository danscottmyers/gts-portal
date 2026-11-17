import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { ReactNode } from 'react';
import type { AuthContextProps } from 'react-oidc-context';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch } from './api';
import {
  PermissionsProvider,
  canAccess,
  resetPermissionsCache,
  strongestRole,
  usePermissions,
  type MeResponse,
  type PortalRole,
} from './permissions';
import { PermissionGuard } from '../app/PermissionGuard';
import { useAuth } from '../app/AuthProvider';

// The provider and guard read auth state. Mock OUR AuthProvider (not
// react-oidc-context) so no UserManager is ever constructed here, and keep
// useAuth a vi.fn() so tests can drive isLoading/isAuthenticated through
// the boot phases (see permissions.authgate.test.tsx for the race tests).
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

// Keep ApiError real (the provider checks instanceof), replace only apiFetch.
vi.mock('./api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('./api')>();
  return { ...actual, apiFetch: vi.fn() };
});

const apiFetchMock = vi.mocked(apiFetch);

const meResponse: MeResponse = {
  sub: 'user-sub-1',
  preferredUsername: 'dmyers',
  isPortalAdmin: false,
  // role-admin is a portal-level screen key with NO backend sub-app row —
  // /me can never carry a grant for it; fixtures hold sub-app keys only.
  roles: [{ subAppKey: 'weather', role: 'viewer' }],
};

beforeEach(() => {
  resetPermissionsCache();
  // Default: auth resolved and signed in — the fetch-ready phase.
  useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: true }));
});

afterEach(() => {
  apiFetchMock.mockReset();
  useAuthMock.mockReset();
});

describe('canAccess (role hierarchy admin > contributor > viewer)', () => {
  const build = (role: 'viewer' | 'contributor' | 'admin') =>
    new Map([['weather', role]]);

  it('viewer holds viewer only', () => {
    const roles = build('viewer');
    expect(canAccess(roles, false, 'weather', 'viewer')).toBe(true);
    expect(canAccess(roles, false, 'weather', 'contributor')).toBe(false);
    expect(canAccess(roles, false, 'weather', 'admin')).toBe(false);
  });

  it('contributor implies viewer', () => {
    const roles = build('contributor');
    expect(canAccess(roles, false, 'weather', 'viewer')).toBe(true);
    expect(canAccess(roles, false, 'weather', 'contributor')).toBe(true);
    expect(canAccess(roles, false, 'weather', 'admin')).toBe(false);
  });

  it('admin implies everything', () => {
    const roles = build('admin');
    expect(canAccess(roles, false, 'weather', 'viewer')).toBe(true);
    expect(canAccess(roles, false, 'weather', 'contributor')).toBe(true);
    expect(canAccess(roles, false, 'weather', 'admin')).toBe(true);
  });

  it('denies unknown sub-app keys and empty role sets', () => {
    expect(canAccess(new Map(), false, 'weather', 'viewer')).toBe(false);
    expect(canAccess(build('viewer'), false, 'role-admin', 'viewer')).toBe(false);
  });

  it('portal admin passes everything, even keys with no role row', () => {
    expect(canAccess(new Map(), true, 'weather', 'admin')).toBe(true);
    expect(canAccess(new Map(), true, 'anything', 'admin')).toBe(true);
  });
});

describe('strongestRole (the shell identity badge)', () => {
  it('returns null when there is no role at all', () => {
    expect(strongestRole([])).toBeNull();
    expect(strongestRole(new Map<string, PortalRole>().values())).toBeNull();
  });

  it('picks the strongest role across sub-app keys (admin > contributor > viewer)', () => {
    // Mirrors the shell's call shape: roles.values() of the /me roles map.
    expect(
      strongestRole(
        new Map<string, PortalRole>([
          ['weather', 'viewer'],
          ['reports', 'contributor'],
        ]).values(),
      ),
    ).toBe('contributor');
    expect(strongestRole(['viewer', 'admin'])).toBe('admin');
    expect(strongestRole(['admin', 'viewer', 'contributor'])).toBe('admin');
    expect(strongestRole(['contributor'])).toBe('contributor');
  });
});

function Probe() {
  const { loading, unauthenticated, error, me, isPortalAdmin, isAdminOfAny, roles, can, reload } =
    usePermissions();
  return (
    <div>
      <div data-testid="loading">{String(loading)}</div>
      <div data-testid="unauthenticated">{String(unauthenticated)}</div>
      <div data-testid="error">{error ? error.code : 'none'}</div>
      <div data-testid="me">{me ? (me.preferredUsername ?? '(no username)') : 'none'}</div>
      <div data-testid="isPortalAdmin">{String(isPortalAdmin)}</div>
      <div data-testid="is-admin-of-any">{String(isAdminOfAny)}</div>
      <div data-testid="roles">
        {[...roles.entries()].map(([key, role]) => `${key}:${role}`).join(',')}
      </div>
      <div data-testid="can-weather-viewer">{String(can('weather', 'viewer'))}</div>
      <div data-testid="can-weather-admin">{String(can('weather', 'admin'))}</div>
      <button type="button" data-testid="reload" onClick={reload}>
        reload
      </button>
    </div>
  );
}

describe('PermissionsProvider', () => {
  it('fetches /v1/me once and exposes the roles map and isPortalAdmin', async () => {
    apiFetchMock.mockResolvedValue(meResponse);

    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );

    expect(await screen.findByTestId('loading')).toHaveTextContent('false');
    expect(apiFetchMock).toHaveBeenCalledTimes(1);
    expect(apiFetchMock.mock.calls[0][0]).toBe('/v1/me');
    expect(screen.getByTestId('me')).toHaveTextContent('dmyers');
    expect(screen.getByTestId('isPortalAdmin')).toHaveTextContent('false');
    expect(screen.getByTestId('roles')).toHaveTextContent('weather:viewer');
    expect(screen.getByTestId('can-weather-viewer')).toHaveTextContent('true');
    expect(screen.getByTestId('can-weather-admin')).toHaveTextContent('false');
    expect(screen.getByTestId('error')).toHaveTextContent('none');
  });

  it('shares ONE /me fetch across remounts (module-level cache)', async () => {
    apiFetchMock.mockResolvedValue(meResponse);

    const { unmount } = render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );
    await screen.findByTestId('me');
    unmount();

    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );

    expect(await screen.findByTestId('me')).toHaveTextContent('dmyers');
    expect(apiFetchMock).toHaveBeenCalledTimes(1);
  });

  it('surfaces a failed /me fetch as an error state and stays retryable', async () => {
    apiFetchMock.mockRejectedValue(
      new ApiError({ status: 401, code: 'AUTH_UNAUTHENTICATED', message: 'Nope.' }),
    );

    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );

    expect(await screen.findByTestId('error')).toHaveTextContent('AUTH_UNAUTHENTICATED');
    expect(screen.getByTestId('loading')).toHaveTextContent('false');
    expect(screen.getByTestId('me')).toHaveTextContent('none');
    // A failed attempt must not poison the module cache.
    expect(apiFetchMock).toHaveBeenCalledTimes(1);
  });

  it('reload() drops the module cache and really refetches /me', async () => {
    const promoted: MeResponse = {
      ...meResponse,
      preferredUsername: null, // backend serializes string? — exercise the null shape
      roles: [{ subAppKey: 'weather', role: 'admin' }],
    };
    apiFetchMock.mockResolvedValueOnce(meResponse).mockResolvedValueOnce(promoted);

    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );

    expect(await screen.findByTestId('roles')).toHaveTextContent('weather:viewer');
    await userEvent.click(screen.getByTestId('reload'));
    expect(await screen.findByTestId('me')).toHaveTextContent('(no username)');
    expect(await screen.findByTestId('roles')).toHaveTextContent('weather:admin');
    expect(apiFetchMock).toHaveBeenCalledTimes(2);
  });
});

describe('isAdminOfAny (the Role Admin screen audience)', () => {
  it('is false for viewer/contributor-only users', async () => {
    apiFetchMock.mockResolvedValue({
      ...meResponse,
      roles: [
        { subAppKey: 'weather', role: 'viewer' },
        { subAppKey: 'reports', role: 'contributor' },
      ],
    });

    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );

    expect(await screen.findByTestId('is-admin-of-any')).toHaveTextContent('false');
  });

  it('is true when any sub-app role is admin, and for portal admins', async () => {
    apiFetchMock.mockResolvedValue({
      ...meResponse,
      roles: [{ subAppKey: 'weather', role: 'admin' }],
    });

    const first = render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );
    expect(await screen.findByTestId('is-admin-of-any')).toHaveTextContent('true');
    first.unmount();

    // Portal admin with NO admin roles anywhere still qualifies.
    resetPermissionsCache();
    apiFetchMock.mockResolvedValue({ ...meResponse, isPortalAdmin: true, roles: [] });
    render(
      <PermissionsProvider>
        <Probe />
      </PermissionsProvider>,
    );
    expect(await screen.findByTestId('is-admin-of-any')).toHaveTextContent('true');
  });
});

function renderGuard(ui: ReactNode) {
  return render(<MemoryRouter>{ui}</MemoryRouter>);
}

describe('PermissionGuard', () => {
  it('renders the loading skeleton while /me is pending', () => {
    apiFetchMock.mockReturnValue(new Promise<never>(() => {}));

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(screen.getByTestId('guard-loading')).toBeInTheDocument();
    expect(screen.queryByText('Protected content')).not.toBeInTheDocument();
  });

  it('renders the sign-in overlay for an explicitly unauthenticated session (no fetch, not an error)', () => {
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: false }));
    // If the provider wrongly fetched, this never-settling promise would hang.
    apiFetchMock.mockReturnValue(new Promise<never>(() => {}));

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(screen.getByText('Sign in required')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByText('Protected content')).not.toBeInTheDocument();
    expect(apiFetchMock).not.toHaveBeenCalled();
  });

  it('renders children when the user holds the minimum role', async () => {
    apiFetchMock.mockResolvedValue(meResponse);

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Protected content')).toBeInTheDocument();
    expect(screen.queryByTestId('guard-loading')).not.toBeInTheDocument();
  });

  it('honors a custom loadingFallback', () => {
    apiFetchMock.mockReturnValue(new Promise<never>(() => {}));

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather" loadingFallback={<p>Custom loading</p>}>
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(screen.getByText('Custom loading')).toBeInTheDocument();
    expect(screen.queryByTestId('guard-loading')).not.toBeInTheDocument();
  });

  it('renders the denied overlay when the role is below the minimum', async () => {
    apiFetchMock.mockResolvedValue(meResponse);

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather" minimum="admin">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Access restricted')).toBeInTheDocument();
    expect(screen.queryByText('Protected content')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Back to home' })).toBeInTheDocument();
  });

  it('renders the denied overlay when the user has no role on the sub-app', async () => {
    apiFetchMock.mockResolvedValue({ ...meResponse, roles: [] });

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Access restricted')).toBeInTheDocument();
  });

  it('lets the portal admin through any guard', async () => {
    apiFetchMock.mockResolvedValue({ ...meResponse, isPortalAdmin: true, roles: [] });

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="anything" minimum="admin">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Protected content')).toBeInTheDocument();
  });

  it('offers sign-in when /me answers 401', async () => {
    apiFetchMock.mockRejectedValue(
      new ApiError({ status: 401, code: 'AUTH_UNAUTHENTICATED', message: 'Nope.' }),
    );

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Sign in required')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.queryByText('Protected content')).not.toBeInTheDocument();
  });

  it('offers retry (and home) on other failures', async () => {
    apiFetchMock.mockRejectedValue(
      new ApiError({ status: 0, code: 'NETWORK_ERROR', message: 'Unreachable.' }),
    );

    renderGuard(
      <PermissionsProvider>
        <PermissionGuard subAppKey="weather">
          <p>Protected content</p>
        </PermissionGuard>
      </PermissionsProvider>,
    );

    expect(await screen.findByText('Something went wrong')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });
});
