import { Route, Routes, Link } from 'react-router-dom';
import { HomePage } from '../features/home/HomePage';
import { requireRegistryEntry } from '../features/registry';
import { PermissionsProvider } from '../lib/permissions';
import { AuthProvider } from './AuthProvider';
import { OidcCallback } from './OidcCallback';
import { PermissionGuard } from './PermissionGuard';
import { PortalShell } from './PortalShell';

/**
 * Router skeleton. The providers wrap every route so auth state and
 * permissions are available everywhere; the shell (Outlet pattern) wraps
 * the portal screens. /callback stays OUTSIDE the shell — it is a
 * transient auth-flow surface, not portal UI (the shell's sign-in overlay
 * would otherwise swallow its failure screen).
 *
 * Route guards take their sub-app key and minimum role from the frontend
 * registry (the backend re-checks everything; design §6).
 */

const weatherEntry = requireRegistryEntry('weather');
const roleAdminEntry = requireRegistryEntry('role-admin');

/** TODO(Task 12): the real Weather screen replaces this placeholder. */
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

/** TODO(Task 13): the real Role Admin screen replaces this placeholder. */
function RoleAdminPagePlaceholder() {
  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">Role Admin</h1>
      <p className="ads-text ads-text--secondary">
        Role admin placeholder — the screen arrives in Task 13.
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
          <Link className="ads-btn ads-btn--primary" to="/">
            Back to the portal
          </Link>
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
          <Route element={<PortalShell />}>
            <Route path="/" element={<HomePage />} />
            <Route
              path={weatherEntry.route}
              element={
                <PermissionGuard subAppKey={weatherEntry.key} minimum={weatherEntry.minimumPermission}>
                  <WeatherPagePlaceholder />
                </PermissionGuard>
              }
            />
            <Route
              path={roleAdminEntry.route}
              element={
                <PermissionGuard
                  subAppKey={roleAdminEntry.key}
                  minimum={roleAdminEntry.minimumPermission}
                >
                  <RoleAdminPagePlaceholder />
                </PermissionGuard>
              }
            />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
        </Routes>
      </PermissionsProvider>
    </AuthProvider>
  );
}
