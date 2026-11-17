/**
 * Device-local time formatting for the weather screen. Separate from
 * WeatherReport.tsx so the component file stays export-only-components
 * (fast-refresh) and the formatters are unit-testable.
 *
 * The locale is pinned to en-US on purpose: NWS coverage is U.S.-only
 * (anything else is rejected with DOMAIN_UNSUPPORTED_LOCATION), so the
 * screen's number/time conventions follow the data source — and tests stay
 * deterministic regardless of the machine's own locale. ICU 72+ renders
 * hour separators as U+202F (narrow no-break space); that is normalized to
 * a plain space so the visible text is the familiar "3 PM".
 */

/** "3 PM" — device-local wall clock for the UTC instant. */
export function formatHour(instant: string): string {
  return new Intl.DateTimeFormat('en-US', { hour: 'numeric' })
    .format(new Date(instant))
    .replace(/\u202F/g, ' ');
}

/** "Nov 16, 2026, 7:45 PM" — the hero's "as of" line. */
export function formatTimestamp(instant: string): string {
  return new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short' })
    .format(new Date(instant))
    .replace(/\u202F/g, ' ');
}
