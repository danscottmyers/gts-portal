import { useCallback } from 'react';

/**
 * Seam over `navigator.geolocation` for the weather screen's "Use my
 * location" button (design.md §7: geolocation on EXPLICIT user action,
 * never on page load).
 *
 * Two deliberate shapes:
 *  - `locate()` wraps `getCurrentPosition` in a promise that NEVER rejects —
 *    every outcome resolves as a value (`granted` or `failed` with a named
 *    reason), so the page's state machine branches on data, not try/catch.
 *  - `navigator.geolocation` is read at CALL time, not at module load, so
 *    test doubles (and Task 14's browser-level Playwright geolocation mock)
 *    inject cleanly however late they arrive.
 *
 * A browser with no geolocation API at all (insecure context, unsupported
 * browser) resolves `unavailable` — the same fallback the page shows for
 * POSITION_UNAVAILABLE, landing the user in search either way.
 */

export interface GeolocationCoords {
  latitude: number;
  longitude: number;
}

/** The three `getCurrentPosition` failure codes, named for the page. */
export type GeolocationFailure = 'denied' | 'unavailable' | 'timeout';

export type GeolocationOutcome =
  | { status: 'granted'; coords: GeolocationCoords }
  | { status: 'failed'; reason: GeolocationFailure };

function reasonFor(code: number): GeolocationFailure {
  if (code === 1) return 'denied'; // GeolocationPositionError.PERMISSION_DENIED
  if (code === 3) return 'timeout'; // GeolocationPositionError.TIMEOUT
  return 'unavailable'; // 2 POSITION_UNAVAILABLE, and any unknown code
}

export function useGeolocation(): { locate: () => Promise<GeolocationOutcome> } {
  const locate = useCallback((): Promise<GeolocationOutcome> => {
    return new Promise((resolve) => {
      // Read at call time — the injectable seam (see the module doc).
      const geolocation = navigator.geolocation;
      if (!geolocation) {
        resolve({ status: 'failed', reason: 'unavailable' });
        return;
      }
      geolocation.getCurrentPosition(
        (position) => {
          resolve({
            status: 'granted',
            coords: {
              latitude: position.coords.latitude,
              longitude: position.coords.longitude,
            },
          });
        },
        (error) => {
          resolve({ status: 'failed', reason: reasonFor(error.code) });
        },
        // timeout: a position that never arrives routes into the page's
        // timeout→search fallback after 10s instead of hanging the button.
        // maximumAge 5 min: for a weather screen a fix up to five minutes
        // old is fresh enough — accept a cached position rather than
        // making the user wait for a fresh one.
        { timeout: 10_000, maximumAge: 300_000 },
      );
    });
  }, []);

  return { locate };
}
