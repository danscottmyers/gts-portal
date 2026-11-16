import { Route, Routes } from 'react-router-dom';
import { PermissionsProvider } from '../lib/permissions';
import { AuthProvider } from './AuthProvider';
import { OidcCallback } from './OidcCallback';

/**
 * Router skeleton. The providers wrap every route so auth state and
 * permissions are available everywhere; Tasks 11-13 replace the
 * placeholder screens with the real shell, Home and Weather screens.
 */

/** TODO(Task 11): the real Home ("My Apps") card grid from /api/v1/subapps. */
function HomePagePlaceholder() {
  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">My Apps</h1>
      <p className="ads-text ads-text--secondary">
        GTS Portal home — screens arrive in Task 11.
      </p>
    </main>
  );
}

/** TODO(Task 12): the real Weather screen behind PermissionGuard('weather'). */
function WeatherPagePlaceholder() {
  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">Today's Weather Report</h1>
      <p className="ads-text ads-text--secondary">
        Weather sub-app placeholder — the screen arrives in Task 12.
      </p>
    </main>
  );
}

function NotFoundPage() {
  return (
    <main className="ads-container">
      <div className="ads-error-boundary">
        <h1 className="ads-error-boundary__title">Page not found</h1>
        <p className="ads-error-boundary__message">
          The page you were looking for does not exist.
        </p>
        <div className="ads-error-boundary__actions">
          <a className="ads-btn ads-btn--primary" href="/">
            Back to the portal
          </a>
        </div>
      </div>
    </main>
  );
}

export function AppRoutes() {
  return (
    <AuthProvider>
      <PermissionsProvider>
        <Routes>
          <Route path="/callback" element={<OidcCallback />} />
          <Route path="/" element={<HomePagePlaceholder />} />
          <Route path="/weather" element={<WeatherPagePlaceholder />} />
          <Route path="*" element={<NotFoundPage />} />
        </Routes>
      </PermissionsProvider>
    </AuthProvider>
  );
}
