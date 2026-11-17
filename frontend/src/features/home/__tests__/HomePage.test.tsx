import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { HomePage } from '../HomePage';
import { ApiError, apiFetch } from '../../../lib/api';
import type { SubAppsResponseDto } from '../homeApi';

/**
 * Home ("My Apps") tests. HomePage reads nothing from auth or the
 * permissions context — the shell gates those phases — so the only mock
 * needed is apiFetch (ApiError stays real via importOriginal).
 */
vi.mock('../../../lib/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../../lib/api')>();
  return { ...actual, apiFetch: vi.fn() };
});

const apiFetchMock = vi.mocked(apiFetch);

const payload = (overrides: Partial<SubAppsResponseDto> = {}): SubAppsResponseDto => ({
  isPortalAdmin: false,
  subApps: [
    { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: 'contributor' },
  ],
  ...overrides,
});

beforeEach(() => {
  apiFetchMock.mockReset();
});

afterEach(() => {
  apiFetchMock.mockReset();
});

/** Home at / with markers on the sub-app routes, so navigation is observable. */
function homeTree() {
  return (
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route path="/" element={<HomePage />} />
        <Route path="/weather" element={<p>weather-screen</p>} />
        <Route path="/reports" element={<p>reports-screen</p>} />
      </Routes>
    </MemoryRouter>
  );
}

describe('HomePage', () => {
  it('renders skeleton cards while /subapps is in flight (no cards yet)', () => {
    apiFetchMock.mockReturnValue(new Promise<never>(() => {}));

    render(homeTree());

    expect(screen.getByRole('heading', { name: 'My Apps' })).toBeInTheDocument();
    expect(screen.getByTestId('home-loading')).toBeInTheDocument();
    expect(screen.queryByTestId('subapp-card-weather')).not.toBeInTheDocument();
  });

  it('surfaces a failed fetch as an error toast with the safe message', async () => {
    apiFetchMock.mockRejectedValue(
      new ApiError({
        status: 500,
        code: 'HTTP_500',
        message: 'Something went wrong on our end. Please try again.',
      }),
    );

    render(homeTree());

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveClass('ads-toast', 'ads-toast--error');
    expect(toast).toHaveTextContent('Something went wrong on our end. Please try again.');
    expect(screen.getByRole('button', { name: 'Retry' })).toBeInTheDocument();
    expect(screen.queryByTestId('subapp-card-weather')).not.toBeInTheDocument();
  });

  it('retry refetches and renders the cards after a failure', async () => {
    const user = userEvent.setup();
    apiFetchMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 0,
          code: 'NETWORK_ERROR',
          message: 'The portal could not reach the server. Check your connection and try again.',
        }),
      )
      .mockResolvedValueOnce(payload());

    render(homeTree());

    await screen.findByRole('alert');
    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(await screen.findByTestId('subapp-card-weather')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(apiFetchMock).toHaveBeenCalledTimes(2);
    expect(apiFetchMock.mock.calls[0][0]).toBe('/v1/subapps');
    expect(apiFetchMock.mock.calls[1][0]).toBe('/v1/subapps');
  });

  it('renders accessible cards with the registry icon, backend name, and the role badge', async () => {
    apiFetchMock.mockResolvedValue(payload());

    render(homeTree());

    const card = await screen.findByTestId('subapp-card-weather');
    expect(card).toHaveAttribute('href', '/weather');
    expect(card).toHaveTextContent('Weather');
    expect(card).toHaveTextContent('⛅'); // registry presentation icon
    expect(card).toHaveTextContent('Contributor');
    expect(card.querySelector('.ads-role-badge--contributor')).toBeInTheDocument();
  });

  it('filters the grid to sub-apps the user can access (backend is the source of truth)', async () => {
    apiFetchMock.mockResolvedValue(
      payload({
        subApps: [
          { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: 'viewer' },
          { key: 'reports', name: 'Reports', icon: null, route: '/reports', myRole: null },
        ],
      }),
    );

    render(homeTree());

    expect(await screen.findByTestId('subapp-card-weather')).toBeInTheDocument();
    expect(screen.queryByTestId('subapp-card-reports')).not.toBeInTheDocument();
  });

  it('shows portal-admin cards whose myRole is null with the Portal Admin badge', async () => {
    apiFetchMock.mockResolvedValue(
      payload({
        isPortalAdmin: true,
        subApps: [
          { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: null },
        ],
      }),
    );

    render(homeTree());

    const card = await screen.findByTestId('subapp-card-weather');
    expect(card.querySelector('.ads-role-badge--admin')).toBeInTheDocument();
    expect(card).toHaveTextContent('Portal Admin');
  });

  it('falls back to the backend icon/route for keys outside the registry', async () => {
    apiFetchMock.mockResolvedValue(
      payload({
        subApps: [
          { key: 'reports', name: 'Reports', icon: '📊', route: '/reports', myRole: 'viewer' },
          { key: 'archive', name: 'Archive', icon: null, route: '/archive', myRole: 'viewer' },
        ],
      }),
    );

    render(homeTree());

    const reports = await screen.findByTestId('subapp-card-reports');
    expect(reports).toHaveAttribute('href', '/reports');
    expect(reports).toHaveTextContent('📊'); // backend icon field
    const archive = await screen.findByTestId('subapp-card-archive');
    expect(archive).toHaveAttribute('href', '/archive');
    expect(archive).toHaveTextContent('🧩'); // generic fallback glyph
  });

  it('shows a friendly empty state when nothing is accessible', async () => {
    apiFetchMock.mockResolvedValue(
      payload({
        subApps: [
          { key: 'weather', name: 'Weather', icon: null, route: '/weather', myRole: null },
        ],
      }),
    );

    render(homeTree());

    expect(await screen.findByText('No apps yet')).toBeInTheDocument();
    expect(screen.queryByTestId('subapp-card-weather')).not.toBeInTheDocument();
  });

  it('navigates to the sub-app route when the card is clicked', async () => {
    const user = userEvent.setup();
    apiFetchMock.mockResolvedValue(payload());

    render(homeTree());

    await user.click(await screen.findByTestId('subapp-card-weather'));
    expect(await screen.findByText('weather-screen')).toBeInTheDocument();
  });
});
