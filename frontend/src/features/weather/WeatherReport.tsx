import { useState } from 'react';
import { formatHour, formatTimestamp } from './format';
import type { TodaySummaryDto, WeatherAlertDto, WeatherReportDto } from './weatherApi';

/**
 * The weather report surface (design.md §8): current-conditions hero,
 * high/low/precip row, horizontally scrollable hourly strip (an even grid
 * from 992px up), and dismissible NWS alert banners. Presentational only —
 * the page owns the state machine, the fetch and the heading.
 *
 * Times are formatted on the DEVICE from the wire's UTC instants, so a
 * stale report shows its own age naturally (the "as of" marker, design.md
 * §7). The formatters live in ./format.ts and pin en-US by design.
 */

/** "64°F", or the em dash for a degenerate feed's null high/low. */
function formatDegrees(value: number | null): string {
  return value === null ? '—' : `${value}°F`;
}

export function WeatherReport({ report }: { report: WeatherReportDto }) {
  return (
    <div className="ads-weather">
      {report.alerts.length > 0 && <AlertBanners alerts={report.alerts} />}
      <WeatherHero report={report} />
      <TodayStats today={report.today} />
      {report.hourly.length > 0 && (
        <HourlyStrip hourly={report.hourly} isTomorrow={report.isTomorrow} />
      )}
    </div>
  );
}

function WeatherHero({ report }: { report: WeatherReportDto }) {
  return (
    <section className="ads-card" aria-label="Current conditions">
      <p className="ads-text ads-text--sm ads-text--secondary" data-testid="weather-as-of">
        As of <time dateTime={report.observedAt}>{formatTimestamp(report.observedAt)}</time>
      </p>
      {report.current === null ? (
        <p className="ads-text ads-text--secondary">No current conditions reported.</p>
      ) : (
        <div className="ads-weather-hero">
          {report.current.icon && (
            <img
              className="ads-weather-hero__icon"
              src={report.current.icon}
              alt=""
              // Decorative: the condition text carries the meaning (alt="").
            />
          )}
          <div>
            <p className="ads-weather-hero__temp">{report.current.tempF}°F</p>
            {report.current.condition && (
              <p className="ads-text ads-text--lg ads-text--secondary" data-testid="weather-condition">
                {report.current.condition}
              </p>
            )}
          </div>
        </div>
      )}
    </section>
  );
}

function TodayStats({ today }: { today: TodaySummaryDto }) {
  return (
    <section className="ads-card" aria-label="Today's forecast">
      <dl className="ads-weather-stats">
        <div className="ads-weather-stats__item">
          <dt className="ads-weather-stats__label">High</dt>
          <dd className="ads-weather-stats__value">{formatDegrees(today.highF)}</dd>
        </div>
        <div className="ads-weather-stats__item">
          <dt className="ads-weather-stats__label">Low</dt>
          <dd className="ads-weather-stats__value">{formatDegrees(today.lowF)}</dd>
        </div>
        <div className="ads-weather-stats__item">
          <dt className="ads-weather-stats__label">Precip</dt>
          <dd className="ads-weather-stats__value">{today.precipChancePct}%</dd>
        </div>
      </dl>
    </section>
  );
}

function HourlyStrip({
  hourly,
  isTomorrow,
}: {
  hourly: WeatherReportDto['hourly'];
  isTomorrow: boolean;
}) {
  return (
    <section aria-label="Hourly forecast">
      {isTomorrow && (
        <p className="ads-text ads-text--sm ads-text--secondary" data-testid="weather-is-tomorrow">
          No more periods today — showing tomorrow's forecast
        </p>
      )}
      <ul className="ads-hourly">
        {hourly.map((point) => (
          <li key={point.time} className="ads-hourly__item">
            <time className="ads-text ads-text--sm ads-text--secondary" dateTime={point.time}>
              {formatHour(point.time)}
            </time>
            <span className="ads-text ads-text--base ads-text--semibold">{point.tempF}°</span>
            <span className="ads-text ads-text--xs ads-text--secondary">
              {point.precipChancePct}%
            </span>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** NWS alerts as dismissible warning banners. Dismissal is LOCAL state keyed
    by the alert title (the backend's dedup key), so a refetch of the same
    report keeps previously dismissed banners hidden — and two alerts that
    share a title dismiss together, mirroring the backend's dedup. */
function AlertBanners({ alerts }: { alerts: WeatherAlertDto[] }) {
  const [dismissed, setDismissed] = useState<ReadonlySet<string>>(new Set());
  const visible = alerts.filter((alert) => !dismissed.has(alert.title));
  if (visible.length === 0) return null;

  return (
    <div data-testid="weather-alerts">
      {visible.map((alert) => (
        <div key={alert.title} className="ads-alert">
          <span className="ads-alert__severity">{alert.severity}</span>
          <div className="ads-alert__body">
            <p className="ads-alert__title">{alert.title}</p>
            <p className="ads-alert__description">{alert.description}</p>
          </div>
          <button
            type="button"
            className="ads-btn ads-btn--secondary"
            aria-label={`Dismiss ${alert.title}`}
            onClick={() =>
              setDismissed((previous) => {
                const next = new Set(previous);
                next.add(alert.title);
                return next;
              })
            }
          >
            Dismiss
          </button>
        </div>
      ))}
    </div>
  );
}
