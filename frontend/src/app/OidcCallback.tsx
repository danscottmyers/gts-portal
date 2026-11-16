import { useAuth } from './AuthProvider';

/**
 * Renders while the OIDC redirect round-trip completes at /callback.
 *
 * The AuthProvider itself detects the auth params in the URL and calls
 * userManager.signinCallback (sign-in redirect AND silent-renew iframe both
 * point here); on success handleSigninCallback navigates back to the page
 * the user started from. This component only shows progress and surfaces
 * a sign-in failure through the error boundary surface.
 */
export function OidcCallback() {
  const auth = useAuth();
  const error = auth.error;

  if (error) {
    return (
      <main className="ads-container">
        <div className="ads-error-boundary">
          <h1 className="ads-error-boundary__title">Sign-in problem</h1>
          <p className="ads-error-boundary__message">{error.message}</p>
          <div className="ads-error-boundary__actions">
            <a className="ads-btn ads-btn--primary" href="/">
              Back to the portal
            </a>
          </div>
        </div>
      </main>
    );
  }

  return (
    <main className="ads-container">
      <p className="ads-text ads-text--secondary">Signing you in…</p>
    </main>
  );
}
