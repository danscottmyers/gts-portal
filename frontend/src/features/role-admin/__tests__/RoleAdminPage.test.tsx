import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../lib/api';
import { fetchSubApps, type SubAppsResponseDto } from '../../home/homeApi';
import {
  fetchRoles,
  grantRole,
  revokeRole,
  type RoleAssignmentDto,
} from '../roleAdminApi';
import { RoleAdminPage } from '../RoleAdminPage';

/**
 * RoleAdminPage tests. Both API seams are mocked — the /subapps module the
 * picker reads and the roles endpoints the mutations call (never the
 * network). The page reads nothing from auth or the permissions context —
 * the route guard gates those phases — so no provider mocks are needed;
 * MemoryRouter exists for the 403 toast's "Back to home" link.
 */

vi.mock('../../home/homeApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../home/homeApi')>();
  return { ...actual, fetchSubApps: vi.fn() };
});

vi.mock('../roleAdminApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../roleAdminApi')>();
  return { ...actual, fetchRoles: vi.fn(), grantRole: vi.fn(), revokeRole: vi.fn() };
});

const fetchSubAppsMock = vi.mocked(fetchSubApps);
const fetchRolesMock = vi.mocked(fetchRoles);
const grantRoleMock = vi.mocked(grantRole);
const revokeRoleMock = vi.mocked(revokeRole);

const subAppsPayload = (overrides: Partial<SubAppsResponseDto> = {}): SubAppsResponseDto => ({
  isPortalAdmin: false,
  subApps: [
    { key: 'weather', name: 'Weather', icon: '⛅', route: '/weather', myRole: 'admin' },
  ],
  ...overrides,
});

const PORTAL_ADMIN_PAYLOAD = subAppsPayload({
  isPortalAdmin: true,
  subApps: [
    { key: 'weather', name: 'Weather', icon: '⛅', route: '/weather', myRole: 'admin' },
    { key: 'reports', name: 'Reports', icon: null, route: '/reports', myRole: 'viewer' },
    { key: 'inventory', name: 'Inventory', icon: null, route: '/inventory', myRole: null },
  ],
});

const WEATHER_ADMIN_PAYLOAD = subAppsPayload({
  isPortalAdmin: false,
  subApps: [
    { key: 'weather', name: 'Weather', icon: '⛅', route: '/weather', myRole: 'admin' },
    { key: 'reports', name: 'Reports', icon: null, route: '/reports', myRole: 'viewer' },
  ],
});

const ALICE = 'keycloak-sub-alice-111';
const BOB = 'keycloak-sub-bob-222';
const DAVE = 'keycloak-sub-dave-444';

const rolesPayload = (): RoleAssignmentDto[] => [
  { userSub: ALICE, role: 'admin' },
  { userSub: BOB, role: 'contributor' },
];

const USER_ID_LABEL = 'User ID (Keycloak sub claim)';

beforeEach(() => {
  fetchSubAppsMock.mockReset();
  fetchRolesMock.mockReset();
  grantRoleMock.mockReset();
  revokeRoleMock.mockReset();
});

afterEach(() => {
  fetchSubAppsMock.mockReset();
  fetchRolesMock.mockReset();
  grantRoleMock.mockReset();
  revokeRoleMock.mockReset();
});

/** The page at /role-admin, with / as a marker so navigation is observable. */
function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/role-admin']}>
      <Routes>
        <Route path="/role-admin" element={<RoleAdminPage />} />
        <Route path="/" element={<p>home-screen</p>} />
      </Routes>
    </MemoryRouter>,
  );
}

/** Boots the page past the picker into a settled roles list. Awaiting the
    roles stage HERE is load-bearing: the roles fetch fires from an effect
    that depends on the picker's completion, and a test that stops observing
    between the two stages can let that effect flush after afterEach's
    mockReset (a late unimplemented-mock fire). */
async function renderWithRoles(roles: RoleAssignmentDto[]) {
  fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
  fetchRolesMock.mockResolvedValue(roles);
  renderPage();
  if (roles.length === 0) {
    await screen.findByTestId('role-admin-roles-empty');
  } else {
    await screen.findByTestId(`role-admin-row-${roles[0].userSub}`);
  }
}

describe('RoleAdminPage — picker scoping', () => {
  it('portal admin: the picker lists every sub-app, including ones they hold no role on', async () => {
    fetchSubAppsMock.mockResolvedValue(PORTAL_ADMIN_PAYLOAD);
    fetchRolesMock.mockResolvedValue([]);
    renderPage();

    expect(await screen.findByTestId('role-admin-option-weather')).toBeInTheDocument();
    expect(screen.getByTestId('role-admin-option-reports')).toBeInTheDocument();
    expect(screen.getByTestId('role-admin-option-inventory')).toBeInTheDocument();
    // Badge presentation matches Home's rule: the caller's own role, else
    // the portal-admin badge where they hold no grant.
    expect(screen.getByTestId('role-admin-option-weather')).toHaveTextContent('Admin');
    expect(screen.getByTestId('role-admin-option-reports')).toHaveTextContent('Viewer');
    expect(screen.getByTestId('role-admin-option-inventory')).toHaveTextContent('Portal Admin');
    // Settle the roles stage too — see renderWithRoles on why.
    expect(await screen.findByTestId('role-admin-roles-empty')).toBeInTheDocument();
  });

  it('defaults to the first administered sub-app and fetches its roles', async () => {
    fetchSubAppsMock.mockResolvedValue(PORTAL_ADMIN_PAYLOAD);
    fetchRolesMock.mockResolvedValue([]);
    renderPage();

    expect(await screen.findByTestId('role-admin-option-weather')).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    expect(screen.getByTestId('role-admin-option-reports')).toHaveAttribute(
      'aria-pressed',
      'false',
    );
    expect(screen.getByRole('heading', { name: 'Weather roles', level: 2 })).toBeInTheDocument();
    // Settled roles stage before asserting the fetch — see renderWithRoles.
    await screen.findByTestId('role-admin-roles-empty');
    expect(fetchRolesMock).toHaveBeenCalledWith('weather');
  });

  it('sub-app admin: the picker is scoped to the sub-apps they administer', async () => {
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock.mockResolvedValue([]);
    renderPage();

    expect(await screen.findByTestId('role-admin-option-weather')).toBeInTheDocument();
    // They hold viewer on reports — the reports app must NOT appear.
    expect(screen.queryByTestId('role-admin-option-reports')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Weather roles', level: 2 })).toBeInTheDocument();
    // Settled roles stage before asserting the fetch — see renderWithRoles.
    await screen.findByTestId('role-admin-roles-empty');
    expect(fetchRolesMock).toHaveBeenCalledWith('weather');
  });

  it('empty picker: a friendly defensive state when nothing is administerable', async () => {
    fetchSubAppsMock.mockResolvedValue(subAppsPayload({ isPortalAdmin: true, subApps: [] }));
    renderPage();

    expect(await screen.findByTestId('role-admin-empty-picker')).toBeInTheDocument();
    expect(fetchRolesMock).not.toHaveBeenCalled();
  });

  it('picker skeleton while /subapps is in flight', () => {
    fetchSubAppsMock.mockReturnValue(new Promise<never>(() => {}));
    renderPage();

    expect(screen.getByTestId('role-admin-picker-loading')).toBeInTheDocument();
  });

  it('roles skeleton while the roles fetch is in flight', async () => {
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock.mockReturnValue(new Promise<RoleAssignmentDto[]>(() => {}));
    renderPage();

    expect(await screen.findByTestId('role-admin-roles-loading')).toBeInTheDocument();
    expect(screen.queryByTestId(`role-admin-row-${ALICE}`)).not.toBeInTheDocument();
  });
});

describe('RoleAdminPage — roles list', () => {
  it('renders assignments in the served order with role badges', async () => {
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    // Served order per the wire contract (role desc, then userSub ordinal).
    // A client-side alphabetical re-sort would move the zulu row — pinned against.
    fetchRolesMock.mockResolvedValue([
      { userSub: 'sub-zulu-999', role: 'admin' },
      { userSub: 'sub-alpha-111', role: 'admin' },
      { userSub: 'sub-mike-555', role: 'contributor' },
      { userSub: 'sub-xray-888', role: 'viewer' },
    ]);
    renderPage();

    await screen.findByTestId('role-admin-row-sub-zulu-999');
    const rows = screen.getAllByTestId(/^role-admin-row-/);
    expect(rows.map((row) => row.getAttribute('data-testid'))).toEqual([
      'role-admin-row-sub-zulu-999',
      'role-admin-row-sub-alpha-111',
      'role-admin-row-sub-mike-555',
      'role-admin-row-sub-xray-888',
    ]);
    expect(rows[0]).toHaveTextContent('sub-zulu-999');
    expect(rows[0].querySelector('.ads-role-badge--admin')).toBeInTheDocument();
    expect(rows[2].querySelector('.ads-role-badge--contributor')).toBeInTheDocument();
    expect(rows[3].querySelector('.ads-role-badge--viewer')).toBeInTheDocument();
  });

  it('empty roles list shows the default-role note', async () => {
    await renderWithRoles([]);

    expect(await screen.findByTestId('role-admin-roles-empty')).toHaveTextContent(
      'No explicit role assignments — users with the default role still have access.',
    );
  });
});

describe('RoleAdminPage — grant flow', () => {
  it('blank User ID: inline validation error, no API call', async () => {
    await renderWithRoles(rolesPayload());
    const user = userEvent.setup();

    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      "Enter the user's Keycloak sub claim.",
    );
    expect(grantRoleMock).not.toHaveBeenCalled();
  });

  it('User ID longer than 64 characters: inline validation error, no API call', async () => {
    await renderWithRoles(rolesPayload());
    const user = userEvent.setup();

    await user.type(screen.getByLabelText(USER_ID_LABEL), 'x'.repeat(65));
    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'User ID must be 64 characters or fewer.',
    );
    expect(grantRoleMock).not.toHaveBeenCalled();
  });

  it('grant: optimistic row appears immediately, then settles on the server response', async () => {
    await renderWithRoles([{ userSub: ALICE, role: 'viewer' }]);
    let settleGrant!: (value: RoleAssignmentDto) => void;
    grantRoleMock.mockImplementation(
      () => new Promise<RoleAssignmentDto>((resolve) => (settleGrant = resolve)),
    );
    const user = userEvent.setup();

    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    await user.click(screen.getByRole('radio', { name: 'Contributor' }));
    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    // Optimistic: the row is there BEFORE the PUT resolves.
    expect(await screen.findByTestId(`role-admin-row-${DAVE}`)).toHaveTextContent('Contributor');
    expect(grantRoleMock).toHaveBeenCalledWith('weather', DAVE, 'contributor');

    // The server's response is authoritative — here it disagrees with what
    // was sent (a raced concurrent grant), and the UI must show its value.
    await act(async () => {
      settleGrant({ userSub: DAVE, role: 'admin' });
    });

    expect(screen.getByTestId(`role-admin-row-${DAVE}`)).toHaveTextContent('Admin');
    expect(
      screen
        .getByTestId(`role-admin-row-${DAVE}`)
        .querySelector('.ads-role-badge--admin'),
    ).toBeInTheDocument();
    expect(screen.getAllByTestId(`role-admin-row-${DAVE}`)).toHaveLength(1);
    expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
  });

  it('granting an already-listed userSub updates that row instead of duplicating it', async () => {
    await renderWithRoles([
      { userSub: ALICE, role: 'viewer' },
      { userSub: BOB, role: 'admin' },
    ]);
    grantRoleMock.mockResolvedValue({ userSub: ALICE, role: 'contributor' });
    const user = userEvent.setup();

    await user.type(screen.getByLabelText(USER_ID_LABEL), ALICE);
    await user.click(screen.getByRole('radio', { name: 'Contributor' }));
    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    // Optimistic in-place role change: ALICE's badge flips at once…
    expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toHaveTextContent('Contributor');
    expect(screen.getAllByTestId(`role-admin-row-${ALICE}`)).toHaveLength(1);

    // …and the settled list is still two rows, the server's role shown.
    await waitFor(() => {
      expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toHaveTextContent('Contributor');
      expect(
        screen
          .getByTestId(`role-admin-row-${ALICE}`)
          .querySelector('.ads-role-badge--contributor'),
      ).toBeInTheDocument();
      expect(
        screen
          .getByTestId(`role-admin-row-${ALICE}`)
          .querySelector('.ads-role-badge--viewer'),
      ).not.toBeInTheDocument();
      expect(screen.getByTestId(`role-admin-row-${BOB}`)).toHaveTextContent('Admin');
      expect(screen.getAllByTestId(`role-admin-row-${ALICE}`)).toHaveLength(1);
    });
    // A settled grant clears the input; the role choice stays.
    expect(screen.getByLabelText(USER_ID_LABEL)).toHaveValue('');
  });

  it('grant failure: the optimistic row rolls back and the error toast appears', async () => {
    await renderWithRoles([{ userSub: ALICE, role: 'viewer' }]);
    grantRoleMock.mockRejectedValue(
      new ApiError({
        status: 500,
        code: 'HTTP_500',
        message: 'Something went wrong on our end. Please try again.',
      }),
    );
    const user = userEvent.setup();

    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Something went wrong on our end. Please try again.',
    );
    expect(screen.queryByTestId(`role-admin-row-${DAVE}`)).not.toBeInTheDocument();
    expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
    // The failed grant keeps its text so it can be retried.
    expect(screen.getByLabelText(USER_ID_LABEL)).toHaveValue(DAVE);
  });
});

describe('RoleAdminPage — revoke flow', () => {
  it('revoke is two-step: arming renames the button and fires no DELETE', async () => {
    await renderWithRoles(rolesPayload());
    const user = userEvent.setup();

    await user.click(screen.getByRole('button', { name: `Revoke ${ALICE}` }));

    const armed = screen.getByRole('button', { name: `Confirm revoke ${ALICE}` });
    expect(armed).toHaveAttribute('aria-pressed', 'true');
    expect(revokeRoleMock).not.toHaveBeenCalled();
    // The other row stays unarmed — one armed row at a time.
    expect(screen.getByRole('button', { name: `Revoke ${BOB}` })).toBeInTheDocument();
  });

  it('confirm fires DELETE and removes the row optimistically', async () => {
    await renderWithRoles(rolesPayload());
    let settleRevoke!: (value: null) => void;
    revokeRoleMock.mockImplementation(
      () => new Promise<null>((resolve) => (settleRevoke = resolve)),
    );
    const user = userEvent.setup();

    await user.click(screen.getByRole('button', { name: `Revoke ${ALICE}` }));
    await user.click(screen.getByRole('button', { name: `Confirm revoke ${ALICE}` }));

    expect(revokeRoleMock).toHaveBeenCalledWith('weather', ALICE);
    // Gone while the DELETE is still in flight.
    expect(screen.queryByTestId(`role-admin-row-${ALICE}`)).not.toBeInTheDocument();
    expect(screen.getByTestId(`role-admin-row-${BOB}`)).toBeInTheDocument();

    await act(async () => {
      settleRevoke(null);
    });
    expect(screen.queryByTestId(`role-admin-row-${ALICE}`)).not.toBeInTheDocument();
  });

  it('revoke failure: the row is restored and the error toast appears', async () => {
    await renderWithRoles(rolesPayload());
    revokeRoleMock.mockRejectedValue(
      new ApiError({
        status: 0,
        code: 'NETWORK_ERROR',
        message: 'The portal could not reach the server. Check your connection and try again.',
      }),
    );
    const user = userEvent.setup();

    await user.click(screen.getByRole('button', { name: `Revoke ${ALICE}` }));
    await user.click(screen.getByRole('button', { name: `Confirm revoke ${ALICE}` }));

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveClass('ads-toast', 'ads-toast--error');
    expect(toast).toHaveTextContent(
      'The portal could not reach the server. Check your connection and try again.',
    );
    expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
    expect(screen.getByTestId(`role-admin-row-${ALICE}`)).toHaveTextContent('Admin');
  });

  it('Escape resets the armed confirm (the pinned reset rule)', async () => {
    await renderWithRoles(rolesPayload());
    const user = userEvent.setup();

    const revokeButton = screen.getByRole('button', { name: `Revoke ${ALICE}` });
    await user.click(revokeButton);
    expect(
      screen.getByRole('button', { name: `Confirm revoke ${ALICE}` }),
    ).toBeInTheDocument();

    // Focus is still on the armed button, so Escape lands on it.
    await user.keyboard('{Escape}');

    expect(screen.getByRole('button', { name: `Revoke ${ALICE}` })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Confirm revoke/ })).not.toBeInTheDocument();
    expect(revokeRoleMock).not.toHaveBeenCalled();
  });
});

describe('RoleAdminPage — concurrency guards', () => {
  it('a grant settling after a sub-app switch must not corrupt the new sub-app list', async () => {
    fetchSubAppsMock.mockResolvedValue(PORTAL_ADMIN_PAYLOAD);
    // weather's roles resolve at once; reports' roles are HELD so the test
    // controls when the new sub-app's list lands (the WeatherPage
    // controlled-promise pattern).
    let resolveReportsRoles!: (value: RoleAssignmentDto[]) => void;
    fetchRolesMock
      .mockResolvedValueOnce([{ userSub: ALICE, role: 'viewer' }])
      .mockImplementationOnce(
        () =>
          new Promise<RoleAssignmentDto[]>((resolve) => {
            resolveReportsRoles = resolve;
          }),
      );
    // The grant hangs until the test releases it — past the switch.
    let settleGrant!: (value: RoleAssignmentDto) => void;
    grantRoleMock.mockImplementation(
      () =>
        new Promise<RoleAssignmentDto>((resolve) => {
          settleGrant = resolve;
        }),
    );
    const user = userEvent.setup();
    renderPage();

    // Boot into weather's list and start a grant that will not settle yet.
    await screen.findByTestId(`role-admin-row-${ALICE}`);
    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    await user.click(screen.getByRole('radio', { name: 'Contributor' }));
    await user.click(screen.getByRole('button', { name: 'Grant role' }));
    expect(await screen.findByTestId(`role-admin-row-${DAVE}`)).toBeInTheDocument();

    // Switch to reports while the grant is still in flight. The weather
    // list must NOT paint under the new heading (derived stale skeleton)…
    await user.click(screen.getByTestId('role-admin-option-reports'));
    expect(screen.queryByTestId(`role-admin-row-${ALICE}`)).not.toBeInTheDocument();
    expect(screen.getByTestId('role-admin-roles-loading')).toBeInTheDocument();

    // …reports' own list lands.
    await act(async () => {
      resolveReportsRoles([{ userSub: BOB, role: 'admin' }]);
    });
    expect(await screen.findByTestId(`role-admin-row-${BOB}`)).toBeInTheDocument();

    // NOW the weather grant settles — its fetch generation is stale, so the
    // settlement must be SKIPPED: no ghost row in reports' list, and the
    // new view is untouched.
    await act(async () => {
      settleGrant({ userSub: DAVE, role: 'contributor' });
    });
    expect(screen.queryByTestId(`role-admin-row-${DAVE}`)).not.toBeInTheDocument();
    expect(screen.getAllByTestId(/^role-admin-row-/)).toHaveLength(1);
    expect(screen.getByTestId(`role-admin-row-${BOB}`)).toHaveTextContent('Admin');
    expect(screen.getByRole('heading', { name: 'Reports roles', level: 2 })).toBeInTheDocument();
    // The grant DID settle server-side, so the form released its busy state
    // even though its row never painted here.
    expect(screen.getByRole('button', { name: 'Grant role' })).toBeEnabled();
  });

  it('mutations serialize: grant and revoke controls disable while a grant is in flight', async () => {
    await renderWithRoles(rolesPayload());
    let settleGrant!: (value: RoleAssignmentDto) => void;
    grantRoleMock.mockImplementation(
      () =>
        new Promise<RoleAssignmentDto>((resolve) => {
          settleGrant = resolve;
        }),
    );
    const user = userEvent.setup();
    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    const grantButton = screen.getByRole('button', { name: 'Grant role' });
    await user.click(grantButton);

    expect(grantRoleMock).toHaveBeenCalledTimes(1);
    // Everything mutable is disabled while the PUT is in flight…
    expect(grantButton).toBeDisabled();
    expect(screen.getByRole('button', { name: `Revoke ${ALICE}` })).toBeDisabled();
    expect(screen.getByRole('button', { name: `Revoke ${BOB}` })).toBeDisabled();

    // …so a second attempt cannot fire a second PUT.
    await user.click(grantButton);
    expect(grantRoleMock).toHaveBeenCalledTimes(1);

    await act(async () => {
      settleGrant({ userSub: DAVE, role: 'contributor' });
    });
    expect(await screen.findByTestId(`role-admin-row-${DAVE}`)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Grant role' })).toBeEnabled();
  });

  it('implicit submit while busy does not double-submit', async () => {
    await renderWithRoles([{ userSub: ALICE, role: 'viewer' }]);
    grantRoleMock.mockImplementation(
      () => new Promise<RoleAssignmentDto>(() => {}), // never settles
    );
    const user = userEvent.setup();
    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    await user.click(screen.getByRole('button', { name: 'Grant role' }));
    expect(grantRoleMock).toHaveBeenCalledTimes(1);

    // Enter in the input cannot implicitly submit: the form's default
    // button is disabled while busy (jsdom enforces that), and the form's
    // own busy guard is the backstop for any other submit path — neither
    // may re-PUT.
    await user.type(screen.getByLabelText(USER_ID_LABEL), '{Enter}');
    fireEvent.submit(screen.getByTestId('role-admin-grant-form'));
    expect(grantRoleMock).toHaveBeenCalledTimes(1);
  });

  it('starting a new mutation clears the previous failure toast (the pinned dismissal rule)', async () => {
    await renderWithRoles([{ userSub: ALICE, role: 'viewer' }]);
    grantRoleMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 500,
          code: 'HTTP_500',
          message: 'First attempt failed.',
        }),
      )
      .mockImplementation(() => new Promise<RoleAssignmentDto>(() => {})); // hangs
    const user = userEvent.setup();
    await user.type(screen.getByLabelText(USER_ID_LABEL), DAVE);
    await user.click(screen.getByRole('button', { name: 'Grant role' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('First attempt failed.');

    // The second grant keeps the input's text (a settled failure does) and
    // clears the toast BEFORE its PUT settles — the mutation half of the
    // pinned "new activity clears the toast" rule.
    await user.click(screen.getByRole('button', { name: 'Grant role' }));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(grantRoleMock).toHaveBeenCalledTimes(2);
    expect(screen.getByTestId(`role-admin-row-${DAVE}`)).toBeInTheDocument();
  });
});

describe('RoleAdminPage — error surfaces', () => {
  it('roles fetch 403: toast with the server message and a Back to home escape', async () => {
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock.mockRejectedValue(
      new ApiError({
        status: 403,
        code: 'AUTH_PERMISSION_DENIED',
        message: "You don't have permission to access this.",
      }),
    );
    const user = userEvent.setup();
    renderPage();

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveClass('ads-toast', 'ads-toast--error');
    expect(toast).toHaveTextContent("You don't have permission to access this.");
    const backHome = screen.getByRole('link', { name: 'Back to home' });
    expect(backHome).toHaveAttribute('href', '/');

    await user.click(backHome);
    expect(await screen.findByText('home-screen')).toBeInTheDocument();
  });

  it('roles fetch 404: toast, an automatic picker re-fetch, and recovery onto a surviving sub-app', async () => {
    // First response still lists weather (the picker is stale); the rebuilt
    // registry response no longer does — the selection falls forward.
    const staleRegistry = subAppsPayload({
      subApps: [
        { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: 'admin' },
        { key: 'reports', name: 'Reports', icon: null, route: '/reports', myRole: 'admin' },
      ],
    });
    const rebuiltRegistry = subAppsPayload({
      subApps: [
        { key: 'reports', name: 'Reports', icon: null, route: '/reports', myRole: 'admin' },
      ],
    });
    // The rebuilt response is held pending so the toast window is stable:
    // otherwise the auto-recovery can complete between the toast's findBy
    // and the next assertion (observed flake) and clear it.
    let releaseRefetch!: (value: SubAppsResponseDto) => void;
    fetchSubAppsMock
      .mockResolvedValueOnce(staleRegistry)
      .mockImplementationOnce(
        () =>
          new Promise<SubAppsResponseDto>((resolve) => {
            releaseRefetch = resolve;
          }),
      );
    fetchRolesMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 404,
          code: 'SUB_APP_NOT_FOUND',
          message: 'The requested sub-app does not exist.',
        }),
      )
      .mockResolvedValueOnce([{ userSub: ALICE, role: 'viewer' }]);
    renderPage();

    // The 404 landed: the toast carries the server message and the manual
    // refresh action, and the automatic picker re-fetch is in flight.
    const toast = await screen.findByRole('alert');
    expect(toast).toHaveTextContent('The requested sub-app does not exist.');
    expect(screen.getByRole('button', { name: 'Refresh sub-apps' })).toBeInTheDocument();
    await waitFor(() => expect(fetchSubAppsMock).toHaveBeenCalledTimes(2));

    // Release the rebuilt registry response: the dead key is gone, the
    // derived selection falls to the survivor, whose roles then load.
    await act(async () => {
      releaseRefetch(rebuiltRegistry);
    });

    expect(await screen.findByTestId('role-admin-option-reports')).toBeInTheDocument();
    expect(screen.queryByTestId('role-admin-option-weather')).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Reports roles', level: 2 })).toBeInTheDocument();
    expect(await screen.findByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
    expect(fetchRolesMock).toHaveBeenNthCalledWith(1, 'weather');
    expect(fetchRolesMock).toHaveBeenNthCalledWith(2, 'reports');
    expect(fetchSubAppsMock).toHaveBeenCalledTimes(2);

    // And recovery is terminal — nothing refetches again on its own.
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(fetchSubAppsMock).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('a 404 for a key the rebuilt picker still lists must not loop the picker re-fetch', async () => {
    // An inconsistency the real backend cannot produce (both endpoints read
    // the same registry) — the auto re-fetch is bounded to once per key.
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock.mockRejectedValue(
      new ApiError({
        status: 404,
        code: 'SUB_APP_NOT_FOUND',
        message: 'The requested sub-app does not exist.',
      }),
    );
    renderPage();

    await screen.findByRole('alert');
    await waitFor(() => expect(fetchSubAppsMock).toHaveBeenCalledTimes(2));

    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(fetchSubAppsMock).toHaveBeenCalledTimes(2);
    // The screen stays honest about the failure instead of spinning.
    expect(screen.getByText('The roles list could not be loaded right now.')).toBeInTheDocument();
  });

  it('roles fetch failure: toast with Retry that re-fetches the roles list', async () => {
    fetchSubAppsMock.mockResolvedValue(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 500,
          code: 'HTTP_500',
          message: 'Something went wrong on our end. Please try again.',
        }),
      )
      .mockResolvedValueOnce(rolesPayload());
    const user = userEvent.setup();
    renderPage();

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveTextContent('Something went wrong on our end. Please try again.');

    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(await screen.findByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
    expect(fetchRolesMock).toHaveBeenCalledTimes(2);
    expect(fetchRolesMock).toHaveBeenNthCalledWith(2, 'weather');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('picker fetch failure: toast with Retry that re-fetches the sub-apps', async () => {
    fetchSubAppsMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 0,
          code: 'NETWORK_ERROR',
          message: 'The portal could not reach the server. Check your connection and try again.',
        }),
      )
      .mockResolvedValueOnce(WEATHER_ADMIN_PAYLOAD);
    fetchRolesMock.mockResolvedValue(rolesPayload());
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByRole('alert')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(await screen.findByTestId('role-admin-option-weather')).toBeInTheDocument();
    expect(fetchSubAppsMock).toHaveBeenCalledTimes(2);
    expect(await screen.findByTestId(`role-admin-row-${ALICE}`)).toBeInTheDocument();
    expect(fetchRolesMock).toHaveBeenCalledWith('weather');
  });
});
