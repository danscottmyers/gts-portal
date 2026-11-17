import { Component, type ErrorInfo, type ReactNode } from 'react';

/**
 * Generic slot boundary (design.md §9): one sub-app crashing must never
 * take down the shell. Each sub-app's route slot renders inside one of
 * these; on a render-phase throw the slot is replaced by the
 * `ads-error-boundary` surface with a Retry that clears the caught error,
 * remounting the slot's subtree fresh.
 *
 * Failures are logged to the console (devtools and any console-telemetry
 * sink); the user sees only the safe customer copy — never the error.
 * routes.tsx wraps the weather and role-admin slots with it.
 */

interface ErrorBoundaryProps {
  children: ReactNode;
  /** Fallback heading; a sub-app slot passes its own. */
  title?: string;
  /** Fallback body copy; a sub-app slot passes its own. */
  message?: string;
}

interface ErrorBoundaryState {
  error: Error | null;
}

const DEFAULT_MESSAGE =
  'This section hit an unexpected problem. Try again — if it keeps happening, reload the page.';

export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  state: ErrorBoundaryState = { error: null };

  static getDerivedStateFromError(error: unknown): ErrorBoundaryState {
    // Render-phase throws are not guaranteed to be Error objects; normalize
    // so the state type stays honest.
    return { error: error instanceof Error ? error : new Error('Unknown rendering error') };
  }

  componentDidCatch(error: unknown, info: ErrorInfo): void {
    console.error('A sub-app crashed while rendering:', error, info.componentStack);
  }

  render(): ReactNode {
    const { error } = this.state;
    if (error === null) return this.props.children;

    return (
      <main className="ads-container">
        <div className="ads-error-boundary">
          <h1 className="ads-error-boundary__title">
            {this.props.title ?? 'Something went wrong'}
          </h1>
          <p className="ads-error-boundary__message">{this.props.message ?? DEFAULT_MESSAGE}</p>
          <div className="ads-error-boundary__actions">
            <button
              type="button"
              className="ads-btn ads-btn--primary"
              onClick={() => this.setState({ error: null })}
            >
              Try again
            </button>
          </div>
        </div>
      </main>
    );
  }
}
