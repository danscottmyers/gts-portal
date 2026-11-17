import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch } from '../../../lib/api';
import { fetchWeatherToday, searchLocations } from '../weatherApi';

/**
 * weatherApi is deliberately thin — these tests pin the URL contract the
 * screen depends on (paths, query shapes, encoding) and that typed ApiErrors
 * propagate untouched for the page's state machine to classify. lib/api's
 * envelope/error behavior is covered by lib/api.test.ts.
 */
vi.mock('../../../lib/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../../lib/api')>();
  return { ...actual, apiFetch: vi.fn() };
});

const apiFetchMock = vi.mocked(apiFetch);

beforeEach(() => {
  apiFetchMock.mockReset();
});

afterEach(() => {
  apiFetchMock.mockReset();
});

describe('weatherApi', () => {
  it('fetchWeatherToday requests /v1/weather/today with lat/lon query params', async () => {
    apiFetchMock.mockResolvedValue({} as never);

    await fetchWeatherToday(36.3728, -94.2081);

    expect(apiFetchMock).toHaveBeenCalledWith('/v1/weather/today?lat=36.3728&lon=-94.2081');
  });

  it('searchLocations requests /v1/weather/search with the encoded query', async () => {
    apiFetchMock.mockResolvedValue([] as never);

    await searchLocations('Bentonville, AR');

    expect(apiFetchMock).toHaveBeenCalledWith('/v1/weather/search?q=Bentonville%2C%20AR');
  });

  it('lets typed ApiErrors propagate for the page to classify', async () => {
    const failure = new ApiError({
      status: 502,
      code: 'UPSTREAM_UNAVAILABLE',
      message: "We're having trouble connecting to our services. Please try again in a moment.",
    });
    apiFetchMock.mockRejectedValue(failure);

    await expect(fetchWeatherToday(1, 2)).rejects.toBe(failure);
  });
});
