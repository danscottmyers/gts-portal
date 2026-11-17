import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../../lib/api';
import { LocationSearch } from '../LocationSearch';
import { searchLocations, type GeocodedLocationDto } from '../weatherApi';

/**
 * LocationSearch behavior tests: debounce (one call per settled query),
 * results rendering, ARIA combobox keyboard operation, no-results and
 * failure states. Only the network call is mocked — searchLocations — so
 * the component's own state machine runs for real.
 */
vi.mock('../weatherApi', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../weatherApi')>();
  return { ...actual, searchLocations: vi.fn() };
});

const searchMock = vi.mocked(searchLocations);

const results: GeocodedLocationDto[] = [
  { label: 'Bentonville, AR', lat: 36.3728, lon: -94.2081 },
  { label: 'Rogers, AR', lat: 36.332, lon: -94.1185 },
];

const INPUT_NAME = 'Search for a location';

beforeEach(() => {
  searchMock.mockReset();
  // Fake only the debounce clocks. `shouldAdvanceTime` keeps RTL's
  // asyncWrapper alive: it schedules a faked setTimeout(0) to drain the
  // microtask queue after every user event, and only a jest-shaped global
  // would make it advance that itself under vitest.
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
});

afterEach(() => {
  vi.clearAllTimers();
  vi.useRealTimers();
  searchMock.mockReset();
});

describe('LocationSearch', () => {
  it('debounces: one search per settled query, not per keystroke', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={vi.fn()} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'bentonville');
    expect(searchMock).not.toHaveBeenCalled();

    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    expect(searchMock).toHaveBeenCalledTimes(1);
    expect(searchMock).toHaveBeenCalledWith('bentonville');
    expect(screen.getAllByRole('option')).toHaveLength(2);
    expect(input).toHaveAttribute('aria-expanded', 'true');
  });

  it('does not search a blank query (the backend would 400 it)', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });

    render(<LocationSearch onSelect={vi.fn()} />);

    await user.type(screen.getByRole('combobox', { name: INPUT_NAME }), '   ');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    expect(searchMock).not.toHaveBeenCalled();
  });

  it('keyboard: ArrowDown activates options, Enter picks the active one', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    const onSelect = vi.fn();
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={onSelect} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    const options = screen.getAllByRole('option');
    expect(options).toHaveLength(2);

    await user.keyboard('{ArrowDown}');
    expect(options[0]).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute('aria-activedescendant', options[0].id);

    await user.keyboard('{ArrowDown}');
    expect(options[1]).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute('aria-activedescendant', options[1].id);

    await user.keyboard('{Enter}');
    expect(onSelect).toHaveBeenCalledTimes(1);
    expect(onSelect).toHaveBeenCalledWith(results[1]);
  });

  it('keyboard: Escape closes the listbox but keeps the query', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={vi.fn()} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });
    expect(screen.getByRole('listbox')).toBeInTheDocument();

    await user.keyboard('{Escape}');
    expect(input).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(input).toHaveValue('benton');
  });

  it('keyboard: ArrowUp moves back (clamped at the first) and reopens at the last after Escape', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    const onSelect = vi.fn();
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={onSelect} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    const options = screen.getAllByRole('option');

    await user.keyboard('{ArrowDown}');
    expect(options[0]).toHaveAttribute('aria-selected', 'true');
    await user.keyboard('{ArrowDown}');
    expect(options[1]).toHaveAttribute('aria-selected', 'true');
    await user.keyboard('{ArrowUp}');
    // Clamped: never past the first option.
    expect(options[0]).toHaveAttribute('aria-selected', 'true');

    // Escape closes; ArrowUp reopens with the LAST option active.
    await user.keyboard('{Escape}');
    await user.keyboard('{ArrowUp}');
    const reopened = screen.getAllByRole('option');
    expect(reopened[reopened.length - 1]).toHaveAttribute('aria-selected', 'true');
    expect(input).toHaveAttribute(
      'aria-activedescendant',
      reopened[reopened.length - 1].id,
    );
  });

  it('keyboard: Enter with no arrow-key movement picks the first option', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    const onSelect = vi.fn();
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={onSelect} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    await user.keyboard('{Enter}');

    expect(onSelect).toHaveBeenCalledTimes(1);
    expect(onSelect).toHaveBeenCalledWith(results[0]);
  });

  it('picks an option by click and hands it to onSelect', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    const onSelect = vi.fn();
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={onSelect} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    await user.click(screen.getByRole('option', { name: 'Bentonville, AR' }));

    expect(onSelect).toHaveBeenCalledTimes(1);
    expect(onSelect).toHaveBeenCalledWith(results[0]);
  });

  it('shows a no-results state naming the query', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    searchMock.mockResolvedValue([]);

    render(<LocationSearch onSelect={vi.fn()} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'nowhere');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    expect(searchMock).toHaveBeenCalledWith('nowhere');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('No matching locations for "nowhere"');
  });

  it('surfaces a failed search with the server message as a status line', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    searchMock.mockRejectedValue(
      new ApiError({
        status: 502,
        code: 'UPSTREAM_UNAVAILABLE',
        message: "We're having trouble connecting to our services. Please try again in a moment.",
      }),
    );

    render(<LocationSearch onSelect={vi.fn()} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'benton');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    expect(screen.getByRole('status')).toHaveTextContent(
      "We're having trouble connecting to our services",
    );
  });

  it('clears state when the query is emptied and never searches blank', async () => {
    const user = userEvent.setup({ delay: null, advanceTimers: vi.advanceTimersByTime });
    searchMock.mockResolvedValue(results);

    render(<LocationSearch onSelect={vi.fn()} />);
    const input = screen.getByRole('combobox', { name: INPUT_NAME });

    await user.type(input, 'ben');
    await act(async () => {
      vi.advanceTimersByTime(300);
    });
    expect(searchMock).toHaveBeenCalledTimes(1);

    await user.clear(input);
    await act(async () => {
      vi.advanceTimersByTime(300);
    });

    expect(searchMock).toHaveBeenCalledTimes(1); // no call for ''
    expect(input).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
  });
});
