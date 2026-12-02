import { render, screen, waitFor } from '@testing-library/react';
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
 * AuthProvider — these render the REAL AuthProvider over the REAL lib/oidc
 * UserManager, so the composition layer (App.tsx → routes.tsx) and the
 * ApiAuthBridge are measured by coverage instead of being silently mocked
 * away. The provider now boots in two phases (runtime OIDC config first —
 * the public /api/v1/config endpoint with the VITE_* env fallback from
 * vite.config.ts test.env — then the OIDC context), and the tests below pin
 * both phases: with an empty sessionStorage no auth network call ever
 * happens after the config resolves.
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
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

describe('App bootstrap (real AuthProvider + oidc UserManager)', () => {
  it('boots the full App tree at / and asks a signed-out visitor to sign in', async () => {
    // First-visit boot with the REAL auth stack: the provider resolves its
    // runtime config (no fetch stub → the endpoint attempt fails in jsdom,
    // the env fallback decides — pinned explicitly in the next test), then
    // getUser() finds no session in sessionStorage, so PermissionsProvider
    // enters the unauthenticated phase and the guard renders the sign-in
    // overlay — the shell and Home cards never mount, and (per the Task 10
    // contract) no API call fires. The authenticated shell composition is
    // covered by PortalShell.test.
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

  it('boots from the runtime /api/v1/config endpoint when it answers', async () => {
    // The P6M posture: one image serves every environment, so the OIDC
    // authority arrives at RUNTIME from the public config endpoint — this
    // proves the real AuthProvider boots from it (and would sign in against
    // the served realm, not whatever the build env carried).
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        if (String(input).includes('/api/v1/config')) {
          return new Response(
            JSON.stringify({
              data: {
                authority: 'http://runtime-realm/realms/runtime',
                clientId: 'runtime-client',
              },
              meta: { timestamp: '2026-12-01T00:00:00.000Z', version: 'v1', requestId: 'req_test' },
            }),
            { status: 200 },
          );
        }
        throw new TypeError(`Unexpected fetch in test: ${String(input)}`);
      }),
    );

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    // The boot completes on runtime config alone (no VITE_* env consulted —
    // the endpoint answered). The sign-in overlay is the signed-out resting
    // state; the manager's authority is proven by oidc.test.ts.
    expect(await screen.findByText('Sign in required')).toBeInTheDocument();
  });

  it('fails LOUDLY into the boot-error surface when no config source exists', async () => {
    // Neither the runtime endpoint nor the VITE_* fallback: the provider
    // must NOT mount the portal against a blank authority — the error
    // surface replaces it (the loud guard, relocated from import time).
    vi.stubEnv('VITE_OIDC_AUTHORITY', '');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', '');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('Failed to fetch');
      }),
    );

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    expect(await screen.findByText("The portal isn't available right now")).toBeInTheDocument();
    expect(screen.queryByText('Sign in required')).not.toBeInTheDocument();
  });

  it('shows the boot skeleton while the runtime config is loading', async () => {
    // The children (router, shell, guards) must NOT mount before the OIDC
    // config exists — a config-less UserManager cannot start a sign-in.
    let resolveConfig: (value: Response) => void = () => {};
    vi.stubGlobal(
      'fetch',
      vi.fn(
        () =>
          new Promise<Response>((resolve) => {
            resolveConfig = resolve;
          }),
      ),
    );

    render(
      <MemoryRouter initialEntries={['/']}>
        <App />
      </MemoryRouter>,
    );

    // Loading: the skeleton surface, and nothing of the portal behind it.
    expect(screen.getByTestId('oidc-boot-loading')).toBeInTheDocument();
    expect(screen.queryByText('Sign in required')).not.toBeInTheDocument();

    // The config arrives → the portal mounts (and, signed out, gates).
    resolveConfig(
      new Response(
        JSON.stringify({
          data: {
            authority: 'http://localhost:8080/realms/gts-portal-dev',
            clientId: 'gts-portal',
          },
          meta: { timestamp: '2026-12-01T00:00:00.000Z', version: 'v1', requestId: 'req_test' },
        }),
        { status: 200 },
      ),
    );
    expect(await screen.findByText('Sign in required')).toBeInTheDocument();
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
    // network: isLoading SETTLES to false, there is no access token, and
    // the state-capturing signinRedirect wrapper is in place. waitFor (not
    // a single findBy) because the probe may first paint while the OIDC
    // context is still initializing — the contract is the settled state.
    await waitFor(() =>
      expect(screen.getByTestId('auth-probe')).toHaveTextContent(
        /^false\|no-token\|function$/,
      ),
    );
  });
});
