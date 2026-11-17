import type { ReactNode } from 'react';
import { Route, Routes, Link } from 'react-router-dom';
import { HomePage } from '../features/home/HomePage';
import { requireRegistryEntry, type SubAppEntry } from '../features/registry';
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
 * Guard wiring comes from each registry entry's guard rule (single source
 * for what guards what; the backend re-checks everything — design §6).
 */

const weatherEntry = requireRegistryEntry('weather');
const roleAdminEntry = requireRegistryEntry('role-admin');

/** Maps a registry entry's guard rule onto PermissionGuard. */
function guardedScreen(entry: SubAppEntry, screen: ReactNode): ReactNode {
  if (entry.guard.kind === 'adminOfAny') {
    return <PermissionGuard adminOfAny>{screen}</PermissionGuard>;
  }
  return (
    <PermissionGuard subAppKey={entry.key} minimum={entry.guard.minimum}>
      {screen}
    </PermissionGuard>
  );
}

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
              element={guardedScreen(weatherEntry, <WeatherPagePlaceholder />)}
            />
            <Route
              path={roleAdminEntry.route}
              element={guardedScreen(roleAdminEntry, <RoleAdminPagePlaceholder />)}
            />
            <Route path="*" element={<NotFoundPage />} />
          </Route>
        </Routes>
      </PermissionsProvider>
    </AuthProvider>
  );
}
