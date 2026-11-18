import { useState } from 'react';
import { Link, NavLink, Outlet, useLocation } from 'react-router-dom';
import { ROLE_LABELS, SUB_APP_REGISTRY, canAccessEntry } from '../features/registry';
import { strongestRole, usePermissions } from '../lib/permissions';
import { AdsAuthOverlay, PermissionsErrorOverlay } from './PermissionGuard';
import { useAuth } from './AuthProvider';

/**
 * The portal shell — the app bar (brand, registry-driven nav, user block)
 * around every routed screen (Outlet pattern).
 *
 * Phases (mirrors lib/permissions):
 *   unauthenticated → the sign-in overlay; NO screen mounts, so no screen
 *                     can fire an unauthorized fetch.
 *   loading         → one quiet skeleton while auth resolves or /me is in
 *                     flight — no flash of empty chrome.
 *   resolved        → the app bar + Outlet.
 *
 * Nav links render only what `permissions.can()` allows (UX only — the
 * backend re-checks everything, design §6); the entries come from the
 * frontend registry (features/registry.ts). The user block shows the OIDC
 * profile identity with the user's strongest role badge, plus sign-out.
 */

const NAV_LINKS_ID = 'portal-navbar-links';

/** Initials for the placeholder avatar: the first letters of the first two
    word-ish parts of preferred_username, falling back to sub, then '?'. */
function initialsFor(preferredUsername: string | undefined, sub: string | undefined): string {
  const source = preferredUsername?.trim() || sub?.trim() || '';
  const parts = source.split(/[^a-z0-9]+/i).filter(Boolean);
  if (parts.length === 0) return '?';
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase();
  return (parts[0][0] + parts[1][0]).toUpperCase();
}

export function PortalShell() {
  const auth = useAuth();
  const permissions = usePermissions();
  const location = useLocation();
  const [menuOpen, setMenuOpen] = useState(false);

  // Any route change closes the mobile menu — adjusted during render (the
  // React-documented pattern; a setState-in-effect would cascade), so
  // programmatic navigation closes it too. The per-link onClick below
  // additionally covers re-clicking the ACTIVE link, where the location
  // does not change.
  const [renderedPath, setRenderedPath] = useState(location.pathname);
  if (renderedPath !== location.pathname) {
    setRenderedPath(location.pathname);
    setMenuOpen(false);
  }

  if (permissions.unauthenticated) {
    return (
      <AdsAuthOverlay
        title="Sign in required"
        message="You need to sign in to access the portal."
        actions={
          <button
            type="button"
            className="ads-btn ads-btn--primary"
            onClick={() => void auth.signinRedirect()}
          >
            Sign in
          </button>
        }
      />
    );
  }

  if (permissions.error) {
    // /me failed (mid-session renewal failure or a transient error): the
    // guard's error overlay replaces the chrome — an empty navbar over real
    // screens would read as "you have no access".
    return <PermissionsErrorOverlay error={permissions.error} />;
  }

  if (permissions.loading) {
    // The live region is a CHILD of the landmark, not its role: role="status"
    // would override <main>'s implicit semantics and leave the reachable
    // state with no main landmark at all (the decision-log claim is that
    // EVERY reachable state renders exactly one).
    return (
      <main className="ads-container" data-testid="shell-loading">
        <div role="status" aria-busy="true">
          <span className="ads-visually-hidden">Loading the portal…</span>
          <div className="ads-skeleton ads-skeleton--text" />
          <div className="ads-skeleton ads-skeleton--text" />
          <div className="ads-skeleton ads-skeleton--text" />
        </div>
      </main>
    );
  }

  const profile = auth.user?.profile;
  const displayName = profile?.name ?? profile?.preferred_username ?? profile?.sub ?? 'Signed in';
  const initials = initialsFor(profile?.preferred_username, profile?.sub);
  const strongest = strongestRole(permissions.roles.values());

  // Registry entries decide their own guard rule ('minimum' on the key, or
  // admin-of-any for the portal-level Role Admin screen).
  const navEntries = SUB_APP_REGISTRY.filter((entry) => canAccessEntry(entry, permissions));

  return (
    <>
      <header
        className={menuOpen ? 'ads-navbar ads-navbar--open' : 'ads-navbar'}
        data-testid="portal-navbar"
      >
        <Link to="/" className="ads-navbar__brand">
          GTS Portal
        </Link>
        <nav id={NAV_LINKS_ID} className="ads-navbar__links" aria-label="Sub-apps">
          {navEntries.map((entry) => (
            <NavLink
              key={entry.key}
              to={entry.route}
              className="ads-navbar__link"
              onClick={() => setMenuOpen(false)}
            >
              <span aria-hidden="true">{entry.icon}</span>
              <span>{entry.name}</span>
            </NavLink>
          ))}
        </nav>
        <div className="ads-navbar__user">
          <div className="ads-user-profile ads-user-profile--compact">
            <span
              className="ads-user-profile__avatar ads-user-profile__avatar--placeholder"
              aria-hidden="true"
            >
              {initials}
            </span>
            <div className="ads-user-profile__meta">
              <p className="ads-user-profile__name">{displayName}</p>
              {permissions.isPortalAdmin ? (
                <span className="ads-role-badge ads-role-badge--admin ads-role-badge--small">
                  Portal Admin
                </span>
              ) : (
                strongest && (
                  <span
                    className={`ads-role-badge ads-role-badge--${strongest} ads-role-badge--small`}
                  >
                    {ROLE_LABELS[strongest]}
                  </span>
                )
              )}
            </div>
          </div>
          <button
            type="button"
            className="ads-btn ads-btn--secondary"
            onClick={() => void auth.signoutRedirect()}
          >
            Sign out
          </button>
          <button
            type="button"
            /* Base + variant per the button conformance rule; the
               ads-navbar__toggle block sits LATER in ads.css, so its
               width/height 44px, padding 0, border 0 and transparent
               background win at equal specificity (its hover wins too),
               the tertiary color is invisible (the icon is the ::before),
               and the shared focus-ring rule names both classes. */
            className="ads-btn ads-btn--tertiary ads-navbar__toggle"
            aria-expanded={menuOpen}
            aria-controls={NAV_LINKS_ID}
            aria-label="Toggle navigation menu"
            data-testid="navbar-toggle"
            onClick={() => setMenuOpen((open) => !open)}
          />
        </div>
      </header>
      <Outlet />
    </>
  );
}
