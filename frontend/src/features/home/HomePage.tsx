import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, toApiError } from '../../lib/api';
import { ROLE_LABELS, findRegistryEntry } from '../registry';
import { fetchSubApps, type SubAppSummaryDto, type SubAppsResponseDto } from './homeApi';

/**
 * Home — "My Apps" (design §8): one card per sub-app the signed-in user can
 * access, from GET /api/v1/subapps. The BACKEND is the source of truth for
 * the LIST and its access filter (myRole != null || isPortalAdmin — there
 * is no second, client-side opinion about access); the frontend registry
 * only shapes each card's presentation (icon/route), falling back to the
 * wire fields for keys it does not know.
 *
 * Auth phases never reach this screen: the shell renders the sign-in
 * overlay or the boot skeleton instead of the Outlet while auth or /me is
 * unresolved, so this fetch always carries a bearer token.
 */

type HomeState =
  | { status: 'loading' }
  | { status: 'error'; error: ApiError }
  | { status: 'ready'; data: SubAppsResponseDto };

const SKELETON_CARDS = [1, 2, 3] as const;

export function HomePage() {
  const [state, setState] = useState<HomeState>({ status: 'loading' });
  const [nonce, setNonce] = useState(0);

  useEffect(() => {
    let active = true;
    fetchSubApps()
      .then((data) => {
        if (active) setState({ status: 'ready', data });
      })
      .catch((cause: unknown) => {
        if (active) setState({ status: 'error', error: toApiError(cause) });
      });
    return () => {
      active = false;
    };
  }, [nonce]);

  const retry = () => {
    setState({ status: 'loading' });
    setNonce((n) => n + 1);
  };

  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">My Apps</h1>
      <p className="ads-text ads-text--secondary">The sub-apps you can open.</p>
      {state.status === 'loading' && <HomeSkeleton />}
      {state.status === 'error' && <HomeErrorToast error={state.error} onRetry={retry} />}
      {state.status === 'ready' && <HomeGrid data={state.data} />}
    </main>
  );
}

function HomeSkeleton() {
  return (
    <div className="ads-grid" role="status" aria-busy="true" data-testid="home-loading">
      <span className="ads-visually-hidden">Loading your apps…</span>
      {SKELETON_CARDS.map((n) => (
        <div key={n} className="ads-card" aria-hidden="true">
          <div className="ads-skeleton ads-skeleton--text" />
          <div className="ads-skeleton ads-skeleton--text" />
          <div className="ads-skeleton ads-skeleton--text" />
        </div>
      ))}
    </div>
  );
}

function HomeErrorToast({ error, onRetry }: { error: ApiError; onRetry: () => void }) {
  return (
    <div className="ads-toast ads-toast--error" role="alert">
      <p className="ads-toast__message">{error.message}</p>
      <div className="ads-toast__actions">
        <button type="button" className="ads-btn ads-btn--secondary" onClick={onRetry}>
          Retry
        </button>
      </div>
    </div>
  );
}

function HomeGrid({ data }: { data: SubAppsResponseDto }) {
  // The backend's own filter, mirrored: a card is accessible when the user
  // holds a role on it OR is a portal admin (myRole may then be null).
  const accessible = data.subApps.filter(
    (subApp) => subApp.myRole !== null || data.isPortalAdmin,
  );

  if (accessible.length === 0) {
    return (
      <div className="ads-card">
        <h2 className="ads-card__title">No apps yet</h2>
        <p className="ads-card__body">
          You don't have access to any sub-apps yet. Ask a portal admin to grant you a role.
        </p>
      </div>
    );
  }

  return (
    <div className="ads-grid">
      {accessible.map((subApp) => (
        <SubAppCard key={subApp.key} subApp={subApp} />
      ))}
    </div>
  );
}

function SubAppCard({ subApp }: { subApp: SubAppSummaryDto }) {
  // Registry shapes the presentation; the backend stays the source of truth
  // for the list (name, myRole) and fills any gap for unknown keys.
  const entry = findRegistryEntry(subApp.key);
  const icon = entry?.icon ?? subApp.icon ?? '🧩';
  const route = entry?.route ?? subApp.route;
  // myRole is null only on a portal admin's card (the filter above).
  const badgeLabel = subApp.myRole ? ROLE_LABELS[subApp.myRole] : 'Portal Admin';
  const badgeModifier = subApp.myRole ?? 'admin';

  return (
    <Link to={route} className="ads-card ads-card--link" data-testid={`subapp-card-${subApp.key}`}>
      <span className="ads-text--xl" aria-hidden="true">
        {icon}
      </span>
      <h2 className="ads-card__title">{subApp.name}</h2>
      <span className={`ads-role-badge ads-role-badge--${badgeModifier}`}>{badgeLabel}</span>
    </Link>
  );
}
