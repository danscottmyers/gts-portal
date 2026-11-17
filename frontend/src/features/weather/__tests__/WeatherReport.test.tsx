import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { formatHour } from '../format';
import { WeatherReport } from '../WeatherReport';
import type { WeatherReportDto } from '../weatherApi';

/**
 * WeatherReport rendering tests — pure fixtures, no mocks: the component is
 * presentational and formats the wire's UTC instants on the (virtual) device.
 * Time assertions stay zone-independent (the 12-hour label pattern plus the
 * exact UTC dateTime attribute) so the suite behaves the same in any CI
 * timezone.
 */

const report = (overrides: Partial<WeatherReportDto> = {}): WeatherReportDto => ({
  locationLabel: 'Bentonville, AR',
  observedAt: '2026-11-16T19:45:00.000Z',
  current: {
    tempF: 62,
    condition: 'Sunny',
    icon: 'https://api.weather.gov/icons/land/day/skc?size=medium',
  },
  today: {
    highF: 64,
    lowF: 54,
    precipChancePct: 70,
    shortForecast: 'Sunny',
    detailedForecast: 'Sunny. High near 64F.',
  },
  hourly: [
    { time: '2026-11-16T20:00:00.000Z', tempF: 62, precipChancePct: 10, condition: 'Sunny' },
    { time: '2026-11-16T21:00:00.000Z', tempF: 60, precipChancePct: 5, condition: 'Clear' },
  ],
  isTomorrow: false,
  alerts: [],
  ...overrides,
});

describe('WeatherReport', () => {
  it('renders the hero: large temp, condition, and the decorative NWS icon', () => {
    const { container } = render(<WeatherReport report={report()} />);

    expect(screen.getByText('62°F')).toBeInTheDocument();
    expect(screen.getByTestId('weather-condition')).toHaveTextContent('Sunny');
    // alt="" makes the icon presentational (no img role) — query structurally.
    const icon = container.querySelector('img');
    expect(icon).not.toBeNull();
    expect(icon).toHaveAttribute('src', 'https://api.weather.gov/icons/land/day/skc?size=medium');
    expect(icon).toHaveAttribute('alt', '');
  });

  it('drops the icon when the feed has none and keeps the condition text', () => {
    const { container } = render(
      <WeatherReport
        report={report({ current: { tempF: 62, condition: 'Sunny', icon: null } })}
      />,
    );

    expect(screen.getByText('62°F')).toBeInTheDocument();
    expect(screen.getByTestId('weather-condition')).toHaveTextContent('Sunny');
    expect(container.querySelector('img')).toBeNull();
  });

  it('says so when the empty feed carries no current conditions', () => {
    render(<WeatherReport report={report({ current: null })} />);

    expect(screen.getByText('No current conditions reported.')).toBeInTheDocument();
    expect(screen.queryByText('62°F')).not.toBeInTheDocument();
  });

  it('marks the report with an "as of" timestamp in a time element', () => {
    render(<WeatherReport report={report()} />);

    const asOf = screen.getByTestId('weather-as-of');
    expect(asOf).toHaveTextContent('As of');
    const stamp = within(asOf).getByRole('time');
    expect(stamp).toHaveAttribute('dateTime', '2026-11-16T19:45:00.000Z');
  });

  it('renders the high/low/precip row', () => {
    render(<WeatherReport report={report()} />);

    expect(screen.getByText('High')).toBeInTheDocument();
    expect(screen.getByText('64°F')).toBeInTheDocument();
    expect(screen.getByText('Low')).toBeInTheDocument();
    expect(screen.getByText('54°F')).toBeInTheDocument();
    expect(screen.getByText('Precip')).toBeInTheDocument();
    expect(screen.getByText('70%')).toBeInTheDocument();
  });

  it('shows em dashes for a degenerate feed with null high/low', () => {
    render(
      <WeatherReport
        report={report({
          today: {
            highF: null,
            lowF: null,
            precipChancePct: 0,
            shortForecast: null,
            detailedForecast: null,
          },
        })}
      />,
    );

    expect(screen.getAllByText('—')).toHaveLength(2);
    expect(screen.getByText('0%')).toBeInTheDocument();
  });

  it('renders each hourly point with a device-local hour label and exact UTC dateTime', () => {
    render(<WeatherReport report={report()} />);

    const strip = screen.getByRole('region', { name: 'Hourly forecast' });
    const items = within(strip).getAllByRole('listitem');
    expect(items).toHaveLength(2);

    const stamps = items.map((item) => within(item).getByRole('time'));
    expect(stamps[0]).toHaveAttribute('dateTime', '2026-11-16T20:00:00.000Z');
    expect(stamps[1]).toHaveAttribute('dateTime', '2026-11-16T21:00:00.000Z');
    // Local wall-clock label ("3 PM" in a US zone, hour-12 pattern anywhere).
    for (const stamp of stamps) {
      expect(stamp.textContent).toMatch(/^\d{1,2} (AM|PM)$/);
    }
    expect(items[0]).toHaveTextContent('62°');
    expect(items[0]).toHaveTextContent('10%');
    expect(items[1]).toHaveTextContent('60°');
    expect(items[1]).toHaveTextContent('5%');
  });

  it('formats an hour as a 12-hour label with a plain space', () => {
    expect(formatHour('2026-11-16T20:00:00.000Z')).toMatch(/^\d{1,2} (AM|PM)$/);
    expect(formatHour('2026-11-16T20:00:00.000Z')).not.toMatch(/\u202F/);
  });

  it('omits the hourly strip when the feed is empty', () => {
    render(<WeatherReport report={report({ hourly: [] })} />);

    expect(screen.queryByRole('region', { name: 'Hourly forecast' })).not.toBeInTheDocument();
  });

  it('announces tomorrow-only strips above the hourly list', () => {
    render(<WeatherReport report={report({ isTomorrow: true })} />);

    expect(screen.getByTestId('weather-is-tomorrow')).toHaveTextContent(
      "No more periods today — showing tomorrow's forecast",
    );
  });

  it('shows no tomorrow notice for a same-day report', () => {
    render(<WeatherReport report={report({ isTomorrow: false })} />);

    expect(screen.queryByTestId('weather-is-tomorrow')).not.toBeInTheDocument();
  });

  it('renders alerts as warning banners with severity, title and description', () => {
    render(
      <WeatherReport
        report={report({
          alerts: [
            {
              severity: 'Moderate',
              title: 'Flood Watch',
              description: 'Flooding possible along low-lying areas through this evening.',
            },
          ],
        })}
      />,
    );

    expect(screen.getByTestId('weather-alerts')).toHaveTextContent('Moderate');
    expect(screen.getByTestId('weather-alerts')).toHaveTextContent('Flood Watch');
    expect(
      screen.getByText('Flooding possible along low-lying areas through this evening.'),
    ).toBeInTheDocument();
  });

  it('dismisses an alert by title and leaves the others visible', async () => {
    const user = userEvent.setup();
    render(
      <WeatherReport
        report={report({
          alerts: [
            { severity: 'Moderate', title: 'Flood Watch', description: 'Flooding possible.' },
            { severity: 'Severe', title: 'Thunderstorm Warning', description: 'Take shelter.' },
          ],
        })}
      />,
    );

    await user.click(screen.getByRole('button', { name: 'Dismiss Flood Watch' }));

    expect(screen.queryByText('Flood Watch')).not.toBeInTheDocument();
    expect(screen.getByText('Thunderstorm Warning')).toBeInTheDocument();
    expect(screen.getByText('Take shelter.')).toBeInTheDocument();
  });

  it('keeps an alert dismissed across a re-render with the same report', async () => {
    const user = userEvent.setup();
    const alerts = [
      { severity: 'Moderate', title: 'Flood Watch', description: 'Flooding possible.' },
    ] as const;
    const { rerender } = render(<WeatherReport report={report({ alerts: [...alerts] })} />);

    await user.click(screen.getByRole('button', { name: 'Dismiss Flood Watch' }));
    rerender(<WeatherReport report={report({ alerts: [...alerts] })} />);

    expect(screen.queryByText('Flood Watch')).not.toBeInTheDocument();
  });

  it('hides a dead NWS icon instead of painting a broken-image artifact', () => {
    const { container, rerender } = render(<WeatherReport report={report()} />);
    const icon = container.querySelector('img');
    expect(icon).not.toBeNull();

    fireEvent.error(icon!);
    expect(container.querySelector('img')).toBeNull();
    // The condition text still carries the meaning.
    expect(screen.getByTestId('weather-condition')).toHaveTextContent('Sunny');

    // While the same dead URL keeps being served it stays hidden…
    rerender(<WeatherReport report={report()} />);
    expect(container.querySelector('img')).toBeNull();

    // …and a different icon URL remounts the icon fresh (a re-attempt, not
    // a resurrection of the failed instance).
    rerender(
      <WeatherReport
        report={report({ current: { tempF: 62, condition: 'Sunny', icon: 'https://api.weather.gov/icons/land/night/skc' } })}
      />,
    );
    expect(container.querySelector('img')).not.toBeNull();
  });
});
