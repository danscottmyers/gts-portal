import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../lib/api';
import { WeatherPage } from '../WeatherPage';
import { fetchWeatherToday, searchLocations, type WeatherReportDto } from '../weatherApi';

/**
 * WeatherPage state-machine tests. Both external seams are mocked — the
 * weatherApi module (never the network) and navigator.geolocation (never a
 * real geolocation prompt, per the task's test rules). The combobox runs
 * for real, so the deny → search → pick → report flow crosses the debounce
 * in real time (~300ms, inside findByRole's default 1s timeout).
 */
vi.mock('../weatherApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../weatherApi')>();
  return { ...actual, fetchWeatherToday: vi.fn(), searchLocations: vi.fn() };
});

const fetchTodayMock = vi.mocked(fetchWeatherToday);
const searchMock = vi.mocked(searchLocations);

const LAT = 36.3728;
const LON = -94.2081;

type SuccessCallback = (position: GeolocationPosition) => void;
type ErrorCallback = (error: GeolocationPositionError) => void;

/** Installs a fake navigator.geolocation; returns its getCurrentPosition mock. */
function stubGeolocation() {
  const getCurrentPosition = vi.fn();
  Object.defineProperty(window.navigator, 'geolocation', {
    configurable: true,
    value: { getCurrentPosition },
  });
  return getCurrentPosition;
}

function fakePosition(): GeolocationPosition {
  return { coords: { latitude: LAT, longitude: LON } } as unknown as GeolocationPosition;
}

function fakeError(code: number): GeolocationPositionError {
  return {
    code,
    message: 'test',
    PERMISSION_DENIED: 1,
    POSITION_UNAVAILABLE: 2,
    TIMEOUT: 3,
  } as unknown as GeolocationPositionError;
}

const report = (overrides: Partial<WeatherReportDto> = {}): WeatherReportDto => ({
  locationLabel: 'Bentonville, AR',
  observedAt: '2026-11-16T19:45:00.000Z',
  current: { tempF: 62, condition: 'Sunny', icon: null },
  today: {
    highF: 64,
    lowF: 54,
    precipChancePct: 70,
    shortForecast: 'Sunny',
    detailedForecast: 'Sunny. High near 64F.',
  },
  hourly: [{ time: '2026-11-16T20:00:00.000Z', tempF: 62, precipChancePct: 10, condition: 'Sunny' }],
  isTomorrow: false,
  alerts: [],
  ...overrides,
});

beforeEach(() => {
  fetchTodayMock.mockReset();
  searchMock.mockReset();
});

afterEach(() => {
  fetchTodayMock.mockReset();
  searchMock.mockReset();
  delete (window.navigator as { geolocation?: unknown }).geolocation;
});

describe('WeatherPage', () => {
  it('idle: explanation and the primary button, geolocation untouched on load', () => {
    const getCurrentPosition = stubGeolocation();

    render(<WeatherPage />);

    expect(screen.getByRole('heading', { name: 'Weather', level: 1 })).toBeInTheDocument();
    expect(screen.getByText("See today's forecast for your location.")).toBeInTheDocument();
    const button = screen.getByRole('button', { name: 'Use my location' });
    expect(button).toHaveClass('ads-btn', 'ads-btn--primary');
    // Geolocation NEVER fires on page load — only on the button click.
    expect(getCurrentPosition).not.toHaveBeenCalled();
  });

  it('clicking the button asks the browser for a position', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation(() => {}); // never resolves
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(getCurrentPosition).toHaveBeenCalledTimes(1);
  });

  it('locating: the button shows its loading state (ads-btn--loading + aria-busy)', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation(() => {}); // hang the prompt
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    const busyButton = screen.getByRole('button', { name: 'Use my location' });
    expect(busyButton).toHaveClass('ads-btn--loading');
    expect(busyButton).toHaveAttribute('aria-busy', 'true');
    expect(fetchTodayMock).not.toHaveBeenCalled();
  });

  it('granted: fetches the report for the coords and renders it', async () => {
    stubGeolocation().mockImplementation((success: SuccessCallback) => {
      success(fakePosition());
    });
    fetchTodayMock.mockResolvedValue(report());
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(fetchTodayMock).toHaveBeenCalledWith(LAT, LON);
    expect(
      await screen.findByRole('heading', { name: 'Bentonville, AR', level: 1 }),
    ).toBeInTheDocument();
    expect(screen.getByText('62°F')).toBeInTheDocument();
    expect(screen.getByTestId('weather-as-of')).toHaveTextContent('As of');
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
  });

  it('loading: the report area shows skeletons while the fetch is in flight', async () => {
    stubGeolocation().mockImplementation((success: SuccessCallback) => {
      success(fakePosition());
    });
    fetchTodayMock.mockReturnValue(new Promise<WeatherReportDto>(() => {}));
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(await screen.findByTestId('weather-loading')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Bentonville, AR', level: 1 })).not.toBeInTheDocument();
  });

  it('denied: falls to the search combobox with a gentle note, no report fetch', async () => {
    stubGeolocation().mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(1));
      },
    );
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(
      await screen.findByRole('combobox', { name: 'Search for a location' }),
    ).toBeInTheDocument();
    expect(screen.getByTestId('weather-search-note')).toHaveTextContent(
      'Location access was declined.',
    );
    expect(fetchTodayMock).not.toHaveBeenCalled();
  });

  it('unavailable: search with the unavailable note', async () => {
    stubGeolocation().mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(2));
      },
    );
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(await screen.findByTestId('weather-search-note')).toHaveTextContent(
      "We couldn't determine your location.",
    );
    expect(screen.getByRole('combobox', { name: 'Search for a location' })).toBeInTheDocument();
  });

  it('search flow: pick a result and the report loads for that location', async () => {
    stubGeolocation().mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(1)); // denied → search
      },
    );
    searchMock.mockResolvedValue([{ label: 'Bentonville, AR', lat: LAT, lon: LON }]);
    fetchTodayMock.mockResolvedValue(report());
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    const input = await screen.findByRole('combobox', { name: 'Search for a location' });
    await user.type(input, 'bentonville');
    const option = await screen.findByRole('option', { name: 'Bentonville, AR' });
    await user.click(option);

    expect(searchMock).toHaveBeenCalledWith('bentonville');
    expect(fetchTodayMock).toHaveBeenCalledWith(LAT, LON);
    expect(
      await screen.findByRole('heading', { name: 'Bentonville, AR', level: 1 }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument();
  });

  it('UPSTREAM_UNAVAILABLE: error toast with the server message, Retry refetches the same coords', async () => {
    stubGeolocation().mockImplementation((success: SuccessCallback) => {
      success(fakePosition());
    });
    fetchTodayMock
      .mockRejectedValueOnce(
        new ApiError({
          status: 502,
          code: 'UPSTREAM_UNAVAILABLE',
          message: "We're having trouble connecting to our services. Please try again in a moment.",
        }),
      )
      .mockResolvedValueOnce(report());
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveClass('ads-toast', 'ads-toast--error');
    expect(toast).toHaveTextContent(
      "We're having trouble connecting to our services. Please try again in a moment.",
    );

    await user.click(screen.getByRole('button', { name: 'Retry' }));

    expect(fetchTodayMock).toHaveBeenCalledTimes(2);
    expect(fetchTodayMock).toHaveBeenNthCalledWith(1, LAT, LON);
    expect(fetchTodayMock).toHaveBeenNthCalledWith(2, LAT, LON);
    expect(
      await screen.findByRole('heading', { name: 'Bentonville, AR', level: 1 }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('AUTH_UNAUTHENTICATED: the same toast treatment as Home (documented divergence)', async () => {
    stubGeolocation().mockImplementation((success: SuccessCallback) => {
      success(fakePosition());
    });
    fetchTodayMock.mockRejectedValue(
      new ApiError({
        status: 401,
        code: 'AUTH_UNAUTHENTICATED',
        message: 'Please check your login credentials and try again.',
      }),
    );
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    const toast = await screen.findByRole('alert');
    expect(toast).toHaveClass('ads-toast', 'ads-toast--error');
    expect(toast).toHaveTextContent('Please check your login credentials and try again.');
    expect(fetchTodayMock).toHaveBeenCalledTimes(1);
  });

  it('DOMAIN_UNSUPPORTED_LOCATION: inline server notice with the search fallback — not a dead end', async () => {
    stubGeolocation().mockImplementation((success: SuccessCallback) => {
      success(fakePosition());
    });
    fetchTodayMock.mockRejectedValue(
      new ApiError({
        status: 422,
        code: 'DOMAIN_UNSUPPORTED_LOCATION',
        message: 'Weather is available for U.S. locations only.',
      }),
    );
    const user = userEvent.setup();

    render(<WeatherPage />);
    await user.click(screen.getByRole('button', { name: 'Use my location' }));

    expect(await screen.findByTestId('weather-search-note')).toHaveTextContent(
      'Weather is available for U.S. locations only.',
    );
    expect(screen.getByRole('combobox', { name: 'Search for a location' })).toBeInTheDocument();
    // Not the toast treatment — an inline notice above a usable search.
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Retry' })).not.toBeInTheDocument();
  });
});
