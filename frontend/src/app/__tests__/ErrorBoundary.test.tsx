import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ErrorBoundary } from '../ErrorBoundary';

/**
 * ErrorBoundary tests via a throwing probe component. React logs render
 * errors loudly even when a boundary catches them; the console.error spy
 * both silences that noise and asserts the boundary's own logging.
 */

let probeShouldThrow = true;

function Probe() {
  if (probeShouldThrow) throw new Error('probe explosion');
  return <p>probe-recovered</p>;
}

beforeEach(() => {
  probeShouldThrow = true;
  vi.spyOn(console, 'error').mockImplementation(() => {});
});

afterEach(() => {
  probeShouldThrow = true;
  vi.restoreAllMocks();
});

describe('ErrorBoundary', () => {
  it('renders its children untouched when nothing throws', () => {
    probeShouldThrow = false;

    render(
      <ErrorBoundary>
        <Probe />
      </ErrorBoundary>,
    );

    expect(screen.getByText('probe-recovered')).toBeInTheDocument();
    expect(screen.queryByText('Something went wrong')).not.toBeInTheDocument();
  });

  it('replaces a crashing child with the ads-error-boundary surface and logs it', () => {
    render(
      <ErrorBoundary>
        <Probe />
      </ErrorBoundary>,
    );

    const surface = screen.getByText('Something went wrong').closest('.ads-error-boundary');
    expect(surface).not.toBeNull();
    expect(screen.getByText(/hit an unexpected problem/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
    expect(screen.queryByText('probe-recovered')).not.toBeInTheDocument();
    // componentDidCatch logs to the console (telemetry seam).
    expect(console.error).toHaveBeenCalled();
  });

  it('Retry clears the error and re-renders the slot fresh', async () => {
    const user = userEvent.setup();

    render(
      <ErrorBoundary>
        <Probe />
      </ErrorBoundary>,
    );
    expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();

    probeShouldThrow = false;
    await user.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('probe-recovered')).toBeInTheDocument();
    expect(screen.queryByText('Something went wrong')).not.toBeInTheDocument();
  });

  it('honors slot-specific title and message overrides', () => {
    render(
      <ErrorBoundary title="Weather isn't available right now" message="custom message copy">
        <Probe />
      </ErrorBoundary>,
    );

    expect(screen.getByText("Weather isn't available right now")).toBeInTheDocument();
    expect(screen.getByText('custom message copy')).toBeInTheDocument();
  });
});
