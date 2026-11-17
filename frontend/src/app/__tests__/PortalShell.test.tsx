import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type { ReactNode } from 'react';
import type { AuthContextProps } from 'react-oidc-context';
import type { User } from 'oidc-client-ts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AppRoutes } from '../routes';
import { PortalShell } from '../PortalShell';
import { useAuth } from '../AuthProvider';
import { fetchSubApps } from '../../features/home/homeApi';
import { fetchRoles } from '../../features/role-admin/roleAdminApi';
import {
  PermissionsProvider,
  resetPermissionsCache,
  type MeResponse,
} from '../../lib/permissions';
import { ApiError, apiFetch } from '../../lib/api';

/**
 * Portal shell tests. Same mocking posture as lib/permissions.test.tsx:
 * OUR AuthProvider is mocked (no UserManager is ever constructed), the
 * permissions provider is REAL and driven through the mocked /v1/me wire,
 * and apiFetch is the only member replaced in lib/api (ApiError stays real).
 */
vi.mock('../AuthProvider', () => ({
  AuthProvider: ({ children }: { children: ReactNode }) => <>{children}</>,
  useAuth: vi.fn(),
}));

vi.mock('../../lib/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../lib/api')>();
  return { ...actual, apiFetch: vi.fn() };
});

vi.mock('../../features/home/homeApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../features/home/homeApi')>();
  return { ...actual, fetchSubApps: vi.fn() };
});

vi.mock('../../features/role-admin/roleAdminApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../features/role-admin/roleAdminApi')>();
  return { ...actual, fetchRoles: vi.fn(), grantRole: vi.fn(), revokeRole: vi.fn() };
});

const apiFetchMock = vi.mocked(apiFetch);
const fetchSubAppsMock = vi.mocked(fetchSubApps);
const fetchRolesMock = vi.mocked(fetchRoles);
const useAuthMock = vi.mocked(useAuth);

function makeAuth(overrides: Partial<AuthContextProps> = {}): AuthContextProps {
  return {
    isLoading: true,
    isAuthenticated: false,
    signinRedirect: vi.fn(),
    signoutRedirect: vi.fn(),
    user: null,
    ...overrides,
  } as unknown as AuthContextProps;
}

const authedUser = {
  profile: { sub: 'user-sub-1', preferred_username: 'dmyers', name: 'Dan Myers' },
} as unknown as User;

const me = (overrides: Partial<MeResponse> = {}): MeResponse => ({
  sub: 'user-sub-1',
  preferredUsername: 'dmyers',
  isPortalAdmin: false,
  roles: [{ subAppKey: 'weather', role: 'viewer' }],
  ...overrides,
});

beforeEach(() => {
  resetPermissionsCache();
  useAuthMock.mockReturnValue(
    makeAuth({ isLoading: false, isAuthenticated: true, user: authedUser }),
  );
});

afterEach(() => {
  apiFetchMock.mockReset();
  fetchSubAppsMock.mockReset();
  fetchRolesMock.mockReset();
  useAuthMock.mockReset();
  resetPermissionsCache();
});

/** The shell around marker screens, so navigation is observable. */
function shellTree() {
  return (
    <MemoryRouter>
      <PermissionsProvider>
        <Routes>
          <Route element={<PortalShell />}>
            <Route path="/" element={<p>home-screen</p>} />
            <Route path="/weather" element={<p>weather-screen</p>} />
          </Route>
        </Routes>
      </PermissionsProvider>
    </MemoryRouter>
  );
}

describe('PortalShell', () => {
  it('renders registry nav links for a portal admin (weather + role-admin)', async () => {
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));

    render(shellTree());

    expect(await screen.findByText('home-screen')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Weather' })).toHaveAttribute('href', '/weather');
    expect(screen.getByRole('link', { name: 'Role Admin' })).toHaveAttribute('href', '/role-admin');
  });

  it('hides Role Admin from a viewer and keeps Weather visible', async () => {
    apiFetchMock.mockResolvedValue(me({ roles: [{ subAppKey: 'weather', role: 'viewer' }] }));

    render(shellTree());

    expect(await screen.findByRole('link', { name: 'Weather' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Role Admin' })).not.toBeInTheDocument();
  });

  it('toggles the hamburger (--open + aria-expanded) and closes it on navigation', async () => {
    const user = userEvent.setup();
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));

    render(shellTree());
    const navbar = await screen.findByTestId('portal-navbar');
    const toggle = screen.getByRole('button', { name: 'Toggle navigation menu' });

    expect(navbar).not.toHaveClass('ads-navbar--open');
    expect(toggle).toHaveAttribute('aria-expanded', 'false');

    await user.click(toggle);
    expect(navbar).toHaveClass('ads-navbar--open');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');

    // Navigating from the open menu closes it.
    await user.click(screen.getByRole('link', { name: 'Weather' }));
    expect(await screen.findByText('weather-screen')).toBeInTheDocument();
    expect(navbar).not.toHaveClass('ads-navbar--open');
    expect(toggle).toHaveAttribute('aria-expanded', 'false');

    // The toggle still works after a route change closed it.
    await user.click(toggle);
    expect(navbar).toHaveClass('ads-navbar--open');
  });

  it('shows the user (initials + name) with a Portal Admin badge for a portal admin', async () => {
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));

    render(shellTree());

    expect(await screen.findByText('Dan Myers')).toBeInTheDocument();
    expect(screen.getByText('DM')).toBeInTheDocument();
    expect(screen.getByText('Portal Admin')).toBeInTheDocument();
  });

  it('badges the strongest sub-app role when the user is not a portal admin', async () => {
    apiFetchMock.mockResolvedValue(
      me({
        roles: [
          { subAppKey: 'weather', role: 'viewer' },
          { subAppKey: 'role-admin', role: 'contributor' },
        ],
      }),
    );

    render(shellTree());

    expect(await screen.findByText('Contributor')).toBeInTheDocument();
    expect(screen.queryByText('Portal Admin')).not.toBeInTheDocument();
    // The strongest role wins; the weaker one is not shown.
    expect(screen.queryByText('Viewer')).not.toBeInTheDocument();
  });

  it('signs out through the auth context', async () => {
    const user = userEvent.setup();
    const signoutRedirect = vi.fn();
    useAuthMock.mockReturnValue(
      makeAuth({ isLoading: false, isAuthenticated: true, user: authedUser, signoutRedirect }),
    );
    apiFetchMock.mockResolvedValue(me());

    render(shellTree());
    expect(await screen.findByText('home-screen')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(signoutRedirect).toHaveBeenCalledTimes(1);
  });

  it('asks an unauthenticated visitor to sign in and mounts no screen (no fetches)', () => {
    useAuthMock.mockReturnValue(makeAuth({ isLoading: false, isAuthenticated: false }));
    apiFetchMock.mockReturnValue(new Promise<never>(() => {}));

    render(shellTree());

    expect(screen.getByText('Sign in required')).toBeInTheDocument();
    expect(screen.queryByText('home-screen')).not.toBeInTheDocument();
    expect(apiFetchMock).not.toHaveBeenCalled();
  });

  it('the unauthenticated overlay’s Sign in button calls signinRedirect', async () => {
    const user = userEvent.setup();
    const signinRedirect = vi.fn();
    useAuthMock.mockReturnValue(
      makeAuth({ isLoading: false, isAuthenticated: false, signinRedirect }),
    );

    render(shellTree());

    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    expect(signinRedirect).toHaveBeenCalledTimes(1);
  });

  it('shows the boot skeleton (shell-loading) while auth or /me is unresolved', () => {
    useAuthMock.mockReturnValue(makeAuth({ isLoading: true, isAuthenticated: false }));

    render(shellTree());

    expect(screen.getByTestId('shell-loading')).toBeInTheDocument();
    expect(screen.queryByText('home-screen')).not.toBeInTheDocument();
  });

  it('renders the /me error overlay (with retry) instead of chrome when /me fails', async () => {
    apiFetchMock.mockRejectedValue(
      new ApiError({ status: 0, code: 'NETWORK_ERROR', message: 'Unreachable.' }),
    );

    render(shellTree());

    expect(await screen.findByText('Something went wrong')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
    // No chrome with an empty nav over it — the overlay replaces the shell.
    expect(screen.queryByTestId('portal-navbar')).not.toBeInTheDocument();
  });

  it('opens the hamburger menu via keyboard (focus + Enter)', async () => {
    const user = userEvent.setup();
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));

    render(shellTree());
    const toggle = await screen.findByRole('button', { name: 'Toggle navigation menu' });

    toggle.focus();
    await user.keyboard('{Enter}');

    expect(screen.getByTestId('portal-navbar')).toHaveClass('ads-navbar--open');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
  });

  it('renders /callback outside the shell (no navbar chrome)', async () => {
    apiFetchMock.mockResolvedValue(me());

    const { container } = render(
      <MemoryRouter initialEntries={['/callback?code=abc&state=xyz']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Signing you in…')).toBeInTheDocument();
    expect(container.querySelector('.ads-navbar')).toBeNull();
  });

  // Fix 1 (review): the Role Admin screen is for anyone who administers at
  // least one sub-app — the backend authorizes portal admins OR sub-app
  // admins for role management (RequireSubAppAdminExtensions).

  it('renders the Role Admin screen for a sub-app admin (admin on weather only)', async () => {
    apiFetchMock.mockResolvedValue(me({ roles: [{ subAppKey: 'weather', role: 'admin' }] }));
    fetchSubAppsMock.mockResolvedValue({
      isPortalAdmin: false,
      subApps: [
        { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: 'admin' },
      ],
    });
    fetchRolesMock.mockResolvedValue([]);

    fetchRolesMock.mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={['/role-admin']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    // The real screen (Task 13) — picker scoped to weather, roles section mounted.
    expect(await screen.findByTestId('role-admin-option-weather')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Weather roles', level: 2 })).toBeInTheDocument();
    // Settle the roles stage before asserting the fetch: it fires from an
    // effect that depends on the picker's completion.
    await screen.findByTestId('role-admin-roles-empty');
    expect(fetchRolesMock).toHaveBeenCalledWith('weather');
    // The nav link follows the same rule.
    expect(screen.getByRole('link', { name: 'Role Admin' })).toBeInTheDocument();
  });

  it('denies /role-admin for a viewer-only user', async () => {
    apiFetchMock.mockResolvedValue(me({ roles: [{ subAppKey: 'weather', role: 'viewer' }] }));

    render(
      <MemoryRouter initialEntries={['/role-admin']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Access restricted')).toBeInTheDocument();
    // The screen itself never mounts — no picker, no roles fetch.
    expect(screen.queryByTestId('role-admin-option-weather')).not.toBeInTheDocument();
    expect(fetchRolesMock).not.toHaveBeenCalled();
    expect(screen.queryByRole('link', { name: 'Role Admin' })).not.toBeInTheDocument();
  });

  it('renders the Role Admin screen for a portal admin', async () => {
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));
    // A portal admin sees every enabled sub-app, including one where their
    // own myRole is null (the picker's isPortalAdmin scoping).
    fetchSubAppsMock.mockResolvedValue({
      isPortalAdmin: true,
      subApps: [
        { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: null },
      ],
    });
    fetchRolesMock.mockResolvedValue([]);

    fetchRolesMock.mockResolvedValue([]);

    render(
      <MemoryRouter initialEntries={['/role-admin']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    expect(await screen.findByTestId('role-admin-option-weather')).toBeInTheDocument();
    expect(screen.getByTestId('role-admin-option-weather')).toHaveTextContent('Portal Admin');
    expect(screen.getByRole('heading', { name: 'Weather roles', level: 2 })).toBeInTheDocument();
    // Settle the roles stage (same reasoning as the sub-app-admin test).
    expect(await screen.findByTestId('role-admin-roles-empty')).toBeInTheDocument();
  });

  it('renders the 404 page under the shell for unknown paths', async () => {
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));

    render(
      <MemoryRouter initialEntries={['/definitely-not-real']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Page not found')).toBeInTheDocument();
    // Shell chrome surrounds the 404.
    expect(screen.getByRole('link', { name: 'GTS Portal' })).toBeInTheDocument();
  });

  it('end-to-end: AppRoutes at / renders the shell and the Home card grid', async () => {
    apiFetchMock.mockResolvedValue(me({ isPortalAdmin: true, roles: [] }));
    fetchSubAppsMock.mockResolvedValue({
      isPortalAdmin: true,
      subApps: [
        { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: null },
      ],
    });

    render(
      <MemoryRouter initialEntries={['/']}>
        <AppRoutes />
      </MemoryRouter>,
    );

    expect(await screen.findByTestId('subapp-card-weather')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'GTS Portal' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
  });
});
