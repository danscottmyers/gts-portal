import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { useGeolocation, type GeolocationOutcome } from '../useGeolocation';

/**
 * useGeolocation is the geolocation seam: a promise that never rejects,
 * mapping the three getCurrentPosition failure codes onto named reasons.
 * jsdom ships no geolocation API, which is itself one of the tested paths.
 * The hook reads navigator.geolocation at CALL time — these tests stub it
 * right on window.navigator, the same seam Playwright mocks in Task 14.
 */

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

function fakePosition(latitude: number, longitude: number): GeolocationPosition {
  return { coords: { latitude, longitude } } as unknown as GeolocationPosition;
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

afterEach(() => {
  delete (window.navigator as { geolocation?: unknown }).geolocation;
});

async function locateOnce(): Promise<GeolocationOutcome> {
  const { result } = renderHook(() => useGeolocation());
  let outcome!: GeolocationOutcome;
  await act(async () => {
    outcome = await result.current.locate();
  });
  return outcome;
}

describe('useGeolocation', () => {
  it('resolves granted with the reported coordinates', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation((success: SuccessCallback) => {
      success(fakePosition(36.3728, -94.2081));
    });

    await expect(locateOnce()).resolves.toEqual({
      status: 'granted',
      coords: { latitude: 36.3728, longitude: -94.2081 },
    });
    // The 10s timeout routes a hanging position into the page's
    // timeout→search fallback; maximumAge accepts a 5-minute-old fix.
    expect(getCurrentPosition).toHaveBeenCalledWith(
      expect.any(Function),
      expect.any(Function),
      { timeout: 10_000, maximumAge: 300_000 },
    );
  });

  it('maps PERMISSION_DENIED (1) to "denied"', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(1));
      },
    );

    await expect(locateOnce()).resolves.toEqual({ status: 'failed', reason: 'denied' });
  });

  it('maps POSITION_UNAVAILABLE (2) to "unavailable"', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(2));
      },
    );

    await expect(locateOnce()).resolves.toEqual({ status: 'failed', reason: 'unavailable' });
  });

  it('maps TIMEOUT (3) to "timeout"', async () => {
    const getCurrentPosition = stubGeolocation();
    getCurrentPosition.mockImplementation(
      (_success: SuccessCallback, failure: ErrorCallback) => {
        failure(fakeError(3));
      },
    );

    await expect(locateOnce()).resolves.toEqual({ status: 'failed', reason: 'timeout' });
  });

  it('resolves "unavailable" when there is no geolocation API at all', async () => {
    // jsdom default: navigator.geolocation is undefined (insecure context /
    // unsupported browser) — the page must still land somewhere useful.
    const outcome = await locateOnce();
    expect(outcome).toEqual({ status: 'failed', reason: 'unavailable' });
  });
});
