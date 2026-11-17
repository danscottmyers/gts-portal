import { useCallback, useRef, useState } from 'react';
import { toApiError, type ApiError } from '../../lib/api';
import { LocationSearch } from './LocationSearch';
import { WeatherReport } from './WeatherReport';
import { useGeolocation, type GeolocationFailure } from './useGeolocation';
import { fetchWeatherToday, type WeatherReportDto } from './weatherApi';

/**
 * Weather — the sub-app's state machine (design.md §8):
 *
 *   idle ──(Use my location)──▶ locating ──(granted)──▶ loading ▶ report
 *                                   │ (denied/unavailable/timeout)   │
 *                                   ▼                                ▼
 *                                 search ◀──(DOMAIN_UNSUPPORTED_LOCATION)┘
 *                                   │ (pick)            ▲
 *                                   └──▶ loading ───────┘ (any other failure
 *                                                        → error toast with
 *                                                        Retry-same-coords or
 *                                                        escape-to-search)
 *
 * Geolocation fires ONLY from the button click — never on page load. A
 * non-granted outcome (or a 422 from the report fetch) falls to the search
 * combobox with a gentle note instead of dead-ending. The failed fetch's
 * coordinates stay in state so the toast's Retry re-runs the same location.
 *
 * 401 is handled like Home's (the documented §9 divergence): the same error
 * toast + Retry, not a sign-in redirect — the shell already renders the
 * sign-in overlay for a whole-portal unauthenticated state, so a 401 here
 * means the token THAT request carried died mid-session.
 *
 * Permission checks live in the route's PermissionGuard — this screen never
 * re-checks them (the backend re-checks every call regardless, design §6).
 */

interface WeatherCoords {
  lat: number;
  lon: number;
}

type WeatherPhase =
  | { kind: 'idle' }
  | { kind: 'locating' }
  | { kind: 'search'; notice: string | null }
  | { kind: 'loading'; coords: WeatherCoords }
  | { kind: 'report'; report: WeatherReportDto; coords: WeatherCoords }
  | { kind: 'error'; error: ApiError; lastCoords: WeatherCoords };

/** Why the search combobox is showing, per geolocation failure. */
const SEARCH_NOTES: Record<GeolocationFailure, string> = {
  denied: 'Location access was declined. Search for your location below.',
  unavailable: "We couldn't determine your location. Search for it below.",
  timeout: 'Getting your location took too long. Search for it below.',
};

export function WeatherPage() {
  const [phase, setPhase] = useState<WeatherPhase>({ kind: 'idle' });
  const { locate } = useGeolocation();

  // Sequence guard: whichever fetch was requested last wins, so a slow
  // response to an abandoned location can never overwrite a newer one.
  const fetchSeq = useRef(0);

  const loadReport = useCallback((coords: WeatherCoords) => {
    const seq = ++fetchSeq.current;
    setPhase({ kind: 'loading', coords });
    fetchWeatherToday(coords.lat, coords.lon)
      .then((report) => {
        if (fetchSeq.current !== seq) return;
        setPhase({ kind: 'report', report, coords });
      })
      .catch((cause: unknown) => {
        if (fetchSeq.current !== seq) return;
        const error = toApiError(cause);
        if (error.code === 'DOMAIN_UNSUPPORTED_LOCATION') {
          // Not a dead end: the server's safe message becomes the search note.
          setPhase({ kind: 'search', notice: error.message });
        } else {
          setPhase({ kind: 'error', error, lastCoords: coords });
        }
      });
  }, []);

  const useMyLocation = () => {
    setPhase({ kind: 'locating' });
    void locate().then((outcome) => {
      if (outcome.status === 'granted') {
        loadReport({ lat: outcome.coords.latitude, lon: outcome.coords.longitude });
      } else {
        setPhase({ kind: 'search', notice: SEARCH_NOTES[outcome.reason] });
      }
    });
  };

  const retry = () => {
    if (phase.kind === 'error') loadReport(phase.lastCoords);
  };

  const heading = phase.kind === 'report' ? phase.report.locationLabel : 'Weather';

  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">{heading}</h1>

      {(phase.kind === 'idle' || phase.kind === 'locating') && (
        <section aria-label="Get your forecast" className="ads-weather">
          <p className="ads-text ads-text--secondary">
            See today's forecast for your location.
          </p>
          <button
            type="button"
            className={
              phase.kind === 'locating'
                ? 'ads-btn ads-btn--primary ads-btn--loading'
                : 'ads-btn ads-btn--primary'
            }
            aria-busy={phase.kind === 'locating' || undefined}
            onClick={useMyLocation}
          >
            Use my location
          </button>
        </section>
      )}

      {phase.kind === 'search' && (
        <section aria-label="Search for a location" className="ads-weather">
          {phase.notice && (
            <p className="ads-text ads-text--secondary" role="status" data-testid="weather-search-note">
              {phase.notice}
            </p>
          )}
          <LocationSearch
            onSelect={(location) => loadReport({ lat: location.lat, lon: location.lon })}
          />
        </section>
      )}

      {phase.kind === 'loading' && <WeatherSkeleton />}

      {phase.kind === 'report' && <WeatherReport report={phase.report} />}

      {phase.kind === 'error' && (
        <div className="ads-toast ads-toast--error" role="alert">
          <p className="ads-toast__message">{phase.error.message}</p>
          <div className="ads-toast__actions">
            <button type="button" className="ads-btn ads-btn--secondary" onClick={retry}>
              Retry
            </button>
            <button
              type="button"
              className="ads-btn ads-btn--secondary"
              onClick={() => setPhase({ kind: 'search', notice: null })}
            >
              Search for a different location
            </button>
          </div>
        </div>
      )}
    </main>
  );
}

function WeatherSkeleton() {
  return (
    <div className="ads-weather" role="status" aria-busy="true" data-testid="weather-loading">
      <span className="ads-visually-hidden">Loading the forecast…</span>
      <div className="ads-card" aria-hidden="true">
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
      </div>
      <div className="ads-card" aria-hidden="true">
        <div className="ads-skeleton ads-skeleton--text" />
        <div className="ads-skeleton ads-skeleton--text" />
      </div>
    </div>
  );
}
