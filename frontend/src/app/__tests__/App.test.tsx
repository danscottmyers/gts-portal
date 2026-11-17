import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
// App.tsx exports DEFAULT (create-vite convention) — named import would be
// undefined and render as an invalid element.
import App from '../../App';
import { AuthProvider, useAuth } from '../AuthProvider';
import { fetchSubApps } from '../../features/home/homeApi';
import { resetPermissionsCache } from '../../lib/permissions';

/**
 * App bootstrap tests. Unlike PortalShell.test.tsx — which mocks OUR
 * AuthProvider — these render the REAL AuthProvider over the REAL
 * lib/oidc UserManager (env config comes from vite.config.ts test.env;
 * with an empty sessionStorage no network call ever happens), so the
 * composition layer (App.tsx → routes.tsx) and the ApiAuthBridge are
 * measured by coverage instead of being silently mocked away.
 */
vi.mock('../../lib/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../lib/api')>();
  // apiFetch is replaced; setTokenProvider stays REAL — the bridge wires it.
  return { ...actual, apiFetch: vi.fn() };
});

vi.mock('../../features/home/homeApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../features/home/homeApi')>();
  return { ...actual, fetchSubApps: vi.fn() };
});

const fetchSubAppsMock = vi.mocked(fetchSubApps);

afterEach(() => {
  fetchSubAppsMock.mockReset();
  resetPermissionsCache();
});

describe('App bootstrap (real AuthProvider + oidc UserManager)', () => {
  it('boots the full App tree at / and asks a signed-out visitor to sign in', async () => {
    // First-visit boot with the REAL auth stack: getUser() finds no session
    // in sessionStorage, so PermissionsProvider enters the unauthenticated
    // phase and the guard renders the sign-in overlay — the shell and Home
    // cards never mount, and (per the Task 10 contract) no API call fires.
    // The authenticated shell composition is covered by PortalShell.test.
    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    // The whole composition — App → AppRoutes → AuthProvider(real) →
    // PermissionsProvider → PortalShell's guard overlay — mounts and settles.
    expect(await screen.findByText('Sign in required')).toBeInTheDocument();
    expect(fetchSubAppsMock).not.toHaveBeenCalled();
  });

  it('exposes the Ashley useAuth surface over the real OIDC context', async () => {
    function Probe(): ReactNode {
      const auth = useAuth();
      return (
        <span data-testid="auth-probe">
          {String(auth.isLoading)}|{auth.user?.access_token ?? 'no-token'}|
          {typeof auth.signinRedirect}
        </span>
      );
    }

    render(
      <AuthProvider>
        <Probe />
      </AuthProvider>,
    );

    // getUser() against an empty session resolves with no user and no
    // network: isLoading settles to false, there is no access token, and
    // the state-capturing signinRedirect wrapper is in place.
    expect(await screen.findByTestId('auth-probe')).toHaveTextContent(
      /^false\|no-token\|function$/,
    );
  });
});
