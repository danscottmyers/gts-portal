import { apiFetch } from '../../lib/api';

/**
 * Wire types + fetches for the weather sub-app (design.md §7): GET
 * /api/v1/weather/today and GET /api/v1/weather/search. Deliberately thin —
 * lib/api owns envelopes, errors and auth; this only names the contract.
 * Field docs mirror Portal.Modules.Weather.TodayReport (camelCase on the
 * wire); every instant is a UTC ISO-8601 string in the envelope's fixed
 * `yyyy-MM-ddTHH:mm:ss.fffZ` shape.
 */

/** Hero block: what it is like right now. */
export interface CurrentConditionsDto {
  tempF: number;
  /** NWS shortForecast of the current period. */
  condition: string | null;
  /** NWS icon URL for the current period — rendered as `<img alt="">`;
      null means no icon (condition text only). */
  icon: string | null;
}

/** High/low/precip row for the displayed day. High/low are null only on a
    degenerate feed (a day with no forecast periods at all). */
export interface TodaySummaryDto {
  highF: number | null;
  lowF: number | null;
  /** Worst-case precipitation chance across the day's periods (0 when none). */
  precipChancePct: number;
  shortForecast: string | null;
  detailedForecast: string | null;
}

/** One hourly strip row. */
export interface HourlyPointDto {
  /** UTC instant. */
  time: string;
  tempF: number;
  /** 0–100; NWS nulls are surfaced as 0. */
  precipChancePct: number;
  condition: string | null;
}

/** One alert banner. */
export interface WeatherAlertDto {
  /** CAP severity word passed through VERBATIM from the NWS feed's
      `properties.severity` (NwsClient maps it 1:1, empty string when the
      feed omits it): "Extreme", "Severe", "Moderate", "Minor", "Unknown".
      NOT the NWS event name — that is `title` ("Flood Watch", …). */
  severity: string;
  /** NWS event name — the backend's dedup key and the UI's dismissal key. */
  title: string;
  description: string;
}

export interface WeatherReportDto {
  /** Human place label, e.g. "Bentonville, AR" (never empty; neutral
      fallback when NWS resolved no place). */
  locationLabel: string;
  /** When the report was assembled (UTC) — the "as of" marker. */
  observedAt: string;
  /** Null only when the feed carried no periods at all. */
  current: CurrentConditionsDto | null;
  today: TodaySummaryDto;
  /** Hourly rows for the displayed day, in feed order. */
  hourly: HourlyPointDto[];
  /** True when no periods remained today (late-night fetch) and the strip
      shows the next local day's periods instead. */
  isTomorrow: boolean;
  alerts: WeatherAlertDto[];
}

/** One search hit as the geocoder endpoint serves it (wire names pinned
    backend-side: `{ label, lat, lon }`). */
export interface GeocodedLocationDto {
  label: string;
  lat: number;
  lon: number;
}

export function fetchWeatherToday(lat: number, lon: number): Promise<WeatherReportDto> {
  return apiFetch<WeatherReportDto>(`/v1/weather/today?lat=${lat}&lon=${lon}`);
}

export function searchLocations(query: string): Promise<GeocodedLocationDto[]> {
  return apiFetch<GeocodedLocationDto[]>(
    `/v1/weather/search?q=${encodeURIComponent(query)}`,
  );
}
