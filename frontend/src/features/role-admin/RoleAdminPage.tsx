import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { toApiError, type ApiError } from '../../lib/api';
import type { PortalRole } from '../../lib/permissions';
import { fetchSubApps, type SubAppSummaryDto } from '../home/homeApi';
import { ROLE_LABELS } from '../registry';
import { RolesList } from './RolesList';
import { GrantForm } from './GrantForm';
import { fetchRoles, grantRole, revokeRole, type RoleAssignmentDto } from './roleAdminApi';

/**
 * Role Admin (design §8) — pick a sub-app, see its explicit role
 * assignments, grant and revoke.
 *
 * Picker scoping (the recorded Task 13 contract): a sub-app appears when
 * the caller ADMINISTERS it — `myRole === 'admin'` — or when the /subapps
 * response says `isPortalAdmin` (a portal admin may administer every
 * enabled sub-app, including ones where their own myRole is null/viewer).
 * The route guard (`adminOfAny`) already guarantees a non-portal admin
 * arrives holding at least one 'admin' role; the empty-picker state below
 * is purely defensive (e.g. a portal admin when NO sub-app is enabled).
 *
 * Mutations are optimistic with server settlement:
 *   - grant  — the row appears (or an existing row's badge changes)
 *              immediately; the PUT's response row REPLACES the optimistic
 *              entry because the server is authoritative; failure rolls
 *              back to the pre-mutation list. An existing userSub updates
 *              in place — the PUT upserts, so the UI must not duplicate.
 *   - revoke — two-step confirm (arm → "Confirm revoke"), the row
 *              disappears on the confirm click, and failure restores it.
 *              DELETE only — PUT-null is not a thing (recorded contract).
 *
 * Errors take one toast with a per-status action (design §9 vocabulary):
 *   403 → the server message + "Back to home" (permissions changed
 *         mid-session; further calls would fail the same way),
 *   404 → the server message + an automatic picker re-fetch (the selected
 *         sub-app vanished from the registry; the derived selection falls
 *         back to the first surviving option),
 *   anything else (network/500/401) → the server message + Retry, which
 *   re-fetches the roles list.
 * Any new activity (a fetch or a mutation starting) clears the toast — the
 * pinned dismissal rule.
 *
 * Consistency guards, same posture as WeatherPage: the roles fetch is
 * seq-guarded so a slow response to an abandoned selection can never
 * overwrite a newer one, and a mutation captures that seq at start so its
 * settlement writes ONLY while no newer roles load began (a key switch or
 * a Retry during an in-flight mutation must not be clobbered by it — the
 * toast still reports the outcome either way). The roles state also
 * carries the key it was loaded FOR, and the render derives the skeleton
 * whenever that key differs from the current selection — the previous
 * sub-app's list can never paint one frame under the new heading.
 */

type PickerState =
  | { status: 'loading' }
  | { status: 'error'; error: ApiError }
  | { status: 'ready'; options: SubAppSummaryDto[] };

type RolesState =
  | { status: 'idle' }
  | { status: 'loading'; key: string }
  | { status: 'ready'; key: string; roles: RoleAssignmentDto[] }
  | { status: 'error'; key: string };

/** A roles state that belongs to the CURRENT selection (see rolesView). */
type LoadedRolesState = Exclude<RolesState, { status: 'idle' }>;

type ToastAction =
  | { kind: 'home' }
  | { kind: 'retry-picker'; label: string }
  | { kind: 'retry-roles'; label: string };

interface Toast {
  message: string;
  action: ToastAction | null;
}

/** The shared failure taxonomy for roles-list fetches AND mutations:
 *   403 → Back to home (permissions changed mid-session),
 *   404 → the message plus the picker's manual refresh button — the
 *         AUTOMATIC picker re-fetch happens separately in applyError,
 *   anything else → Retry (re-fetches the roles list). */
function failureToast(error: ApiError): Toast {
  if (error.status === 403) {
    return { message: error.message, action: { kind: 'home' } };
  }
  if (error.status === 404) {
    return { message: error.message, action: { kind: 'retry-picker', label: 'Refresh sub-apps' } };
  }
  return { message: error.message, action: { kind: 'retry-roles', label: 'Retry' } };
}

export function RoleAdminPage() {
  const [pickerState, setPickerState] = useState<PickerState>({ status: 'loading' });
  const [pickerNonce, setPickerNonce] = useState(0);
  const [selectedKey, setSelectedKey] = useState<string | null>(null);
  const [rolesState, setRolesState] = useState<RolesState>({ status: 'idle' });
  const [confirmUserSub, setConfirmUserSub] = useState<string | null>(null);
  const [mutationPending, setMutationPending] = useState(false);
  const [toast, setToast] = useState<Toast | null>(null);

  // Sequence guard: whichever roles fetch was requested last wins — and a
  // mutation's settlement only lands while its own fetch generation is
  // still the newest (see the module doc).
  const rolesSeq = useRef(0);
  // The last key a 404 auto-refetched the picker for. The auto re-fetch is
  // bounded to ONCE per key: if the picker still lists a key whose roles
  // endpoint 404s (a registry inconsistency the real backend cannot
  // produce — both read the same registry), refetching on every failure
  // would spin forever. A successful roles load clears it, so a later
  // genuine deletion auto-recovers again.
  const lastNotFoundKey = useRef<string | null>(null);

  /** Rebuilds the sub-app picker (skeleton while in flight) and bumps the
      fetch nonce; used by the 404 auto-recovery and the toast's refresh
      action. Stable: it touches only the setters. */
  const refreshPicker = useCallback(() => {
    setPickerState({ status: 'loading' });
    setPickerNonce((n) => n + 1);
  }, []);

  const applyError = useCallback(
    (error: ApiError, key: string) => {
      setToast(failureToast(error));
      if (error.status === 404 && lastNotFoundKey.current !== key) {
        lastNotFoundKey.current = key;
        // The selected sub-app is gone from the registry — rebuild the
        // picker; the derived selection falls back to the first survivor.
        refreshPicker();
      }
    },
    [refreshPicker],
  );

  useEffect(() => {
    let active = true;
    fetchSubApps()
      .then((data) => {
        if (active) {
          setPickerState({
            status: 'ready',
            options: data.subApps.filter(
              (subApp) => data.isPortalAdmin || subApp.myRole === 'admin',
            ),
          });
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          const error = toApiError(cause);
          setPickerState({ status: 'error', error });
          setToast({
            message: error.message,
            action: { kind: 'retry-picker', label: 'Retry' },
          });
        }
      });
    return () => {
      active = false;
    };
  }, [pickerNonce]);

  const loadRoles = useCallback(
    (key: string) => {
      const seq = ++rolesSeq.current;
      // The synchronous resets below (skeleton flip; stale armed confirm
      // and toast dropped BEFORE the fetch) are intentional — see the
      // loadRoles call site's comment for the rationale.
      setRolesState({ status: 'loading', key });
      setConfirmUserSub(null);
      setToast(null); // pinned dismissal rule: new activity clears the toast
      fetchRoles(key)
        .then((roles) => {
          if (rolesSeq.current !== seq) return;
          lastNotFoundKey.current = null;
          setRolesState({ status: 'ready', key, roles });
        })
        .catch((cause: unknown) => {
          if (rolesSeq.current !== seq) return;
          setRolesState({ status: 'error', key });
          applyError(toApiError(cause), key);
        });
    },
    [applyError],
  );

  const options = pickerState.status === 'ready' ? pickerState.options : [];
  // Derived selection: the picked key when it survives a picker refresh,
  // else the first administered option (null while loading/empty).
  const selected =
    pickerState.status === 'ready'
      ? (options.find((option) => option.key === selectedKey) ?? options[0] ?? null)
      : null;
  const selectedKeyNow = selected?.key ?? null;

  // Derived view of the roles state against the CURRENT selection: a state
  // left over from a PREVIOUS key renders as the skeleton, so the old list
  // can never paint one frame under the new heading between the picker
  // click and the roles load's own loading flip.
  const rolesView: LoadedRolesState | null =
    rolesState.status !== 'idle' && rolesState.key === selectedKeyNow ? rolesState : null;

  useEffect(() => {
    // No idle-reset branch: when the selection is null (picker loading,
    // empty or errored) the roles section is not rendered at all, and the
    // next selection always starts from loadRoles' own loading state.
    //
    // The load's synchronous resets (skeleton flip; stale armed confirm and
    // toast dropped BEFORE the fetch) are intentional — one bounded render,
    // the standard key-driven refetch reset. Not a cascading-render bug.
    // eslint-disable-next-line react/set-state-in-effect
    if (selectedKeyNow !== null) loadRoles(selectedKeyNow);
  }, [selectedKeyNow, loadRoles]);

  /** Grant: optimistic add (or in-place role change when the userSub is
      already listed), settled on the server's returned row. */
  const grant = async (userSub: string, role: PortalRole): Promise<boolean> => {
    const key = selectedKeyNow;
    if (
      key === null ||
      mutationPending ||
      rolesState.status !== 'ready' ||
      rolesState.key !== key
    ) {
      return false;
    }
    const seqAtStart = rolesSeq.current;
    const before = rolesState.roles;
    const optimistic = before.some((assignment) => assignment.userSub === userSub)
      ? before.map((assignment) =>
          assignment.userSub === userSub ? { userSub, role } : assignment,
        )
      : [...before, { userSub, role }];
    setRolesState({ status: 'ready', key, roles: optimistic });
    setMutationPending(true);
    setToast(null); // pinned dismissal rule
    try {
      const saved = await grantRole(key, userSub, role);
      if (rolesSeq.current === seqAtStart) {
        setRolesState({
          status: 'ready',
          key,
          roles: optimistic.map((assignment) =>
            assignment.userSub === saved.userSub ? saved : assignment,
          ),
        });
      }
      return true;
    } catch (cause) {
      if (rolesSeq.current === seqAtStart) {
        setRolesState({ status: 'ready', key, roles: before }); // rollback
      }
      applyError(toApiError(cause), key);
      return false;
    } finally {
      setMutationPending(false);
    }
  };

  /** Revoke: optimistic removal on the confirm click; DELETE is idempotent,
      so success needs no further reconciliation. */
  const revoke = async (userSub: string): Promise<void> => {
    const key = selectedKeyNow;
    if (
      key === null ||
      mutationPending ||
      rolesState.status !== 'ready' ||
      rolesState.key !== key
    ) {
      return;
    }
    const seqAtStart = rolesSeq.current;
    const before = rolesState.roles;
    setRolesState({ status: 'ready', key, roles: before.filter((a) => a.userSub !== userSub) });
    setConfirmUserSub(null);
    setMutationPending(true);
    setToast(null); // pinned dismissal rule
    try {
      await revokeRole(key, userSub);
    } catch (cause) {
      if (rolesSeq.current === seqAtStart) {
        setRolesState({ status: 'ready', key, roles: before }); // rollback
      }
      applyError(toApiError(cause), key);
    } finally {
      setMutationPending(false);
    }
  };

  const runToastAction = () => {
    if (toast?.action?.kind === 'retry-picker') {
      setToast(null);
      refreshPicker();
      // Reload the current selection's roles too: if the rebuild moves the
      // selection, the seq guard drops this older fetch; if it does not
      // (the key survived), this is the only roles retry.
      if (selectedKeyNow !== null) loadRoles(selectedKeyNow);
    } else if (toast?.action?.kind === 'retry-roles' && selectedKeyNow !== null) {
      setToast(null);
      loadRoles(selectedKeyNow);
    }
    // 'home' needs no handler — the Link navigates (and unmounts this page).
  };

  return (
    <main className="ads-container">
      <h1 className="ads-heading ads-heading--h1">Role Admin</h1>
      <p className="ads-text ads-text--secondary">
        Grant and revoke sub-app roles. Every change is audited server-side.
      </p>

      {toast !== null && (
        <div className="ads-toast ads-toast--error" role="alert">
          <p className="ads-toast__message">{toast.message}</p>
          {toast.action !== null && (
            <div className="ads-toast__actions">
              {toast.action.kind === 'home' ? (
                <Link className="ads-btn ads-btn--secondary" to="/">
                  Back to home
                </Link>
              ) : (
                <button
                  type="button"
                  className="ads-btn ads-btn--secondary"
                  onClick={runToastAction}
                >
                  {toast.action.label}
                </button>
              )}
            </div>
          )}
        </div>
      )}

      <div className="ads-role-admin">
        {pickerState.status === 'loading' && <PickerSkeleton />}

        {pickerState.status === 'ready' && options.length === 0 && (
          <div className="ads-card" data-testid="role-admin-empty-picker">
            <h2 className="ads-card__title">Nothing to administer yet</h2>
            <p className="ads-card__body">
              You have admin access, but no sub-apps are available to manage right
              now. Check back later.
            </p>
          </div>
        )}

        {pickerState.status === 'ready' && selected !== null && (
          <>
            <section aria-labelledby="role-admin-picker-heading">
              <h2 id="role-admin-picker-heading" className="ads-heading ads-heading--h2">
                Sub-apps
              </h2>
              <ul className="ads-role-admin__picker">
                {options.map((option) => {
                  const isSelected = option.key === selected.key;
                  // Same presentation rule as Home's cards: the caller's own
                  // role on the sub-app, or the portal-admin badge where
                  // they hold no grant.
                  const badgeLabel = option.myRole ? ROLE_LABELS[option.myRole] : 'Portal Admin';
                  const badgeModifier = option.myRole ?? 'admin';
                  return (
                    <li key={option.key}>
                      <button
                        type="button"
                        className={
                          isSelected
                            ? 'ads-btn ads-btn--secondary ads-role-admin__picker-option ads-role-admin__picker-option--selected'
                            : 'ads-btn ads-btn--secondary ads-role-admin__picker-option'
                        }
                        aria-pressed={isSelected}
                        data-testid={`role-admin-option-${option.key}`}
                        onClick={() => setSelectedKey(option.key)}
                      >
                        <span>{option.name}</span>
                        <span className={`ads-role-badge ads-role-badge--${badgeModifier}`}>
                          {badgeLabel}
                        </span>
                      </button>
                    </li>
                  );
                })}
              </ul>
            </section>

            <section aria-labelledby="role-admin-roles-heading">
              <h2 id="role-admin-roles-heading" className="ads-heading ads-heading--h2">
                {selected.name} roles
              </h2>
              {(rolesView === null || rolesView.status === 'loading') && <RolesSkeleton />}
              {rolesView?.status === 'error' && (
                <p className="ads-text ads-text--secondary">
                  The roles list could not be loaded right now.
                </p>
              )}
              {rolesView?.status === 'ready' && (
                <>
                  <RolesList
                    roles={rolesView.roles}
                    confirmUserSub={confirmUserSub}
                    onArmRevoke={setConfirmUserSub}
                    onConfirmRevoke={(userSub) => void revoke(userSub)}
                    busy={mutationPending}
                  />
                  <GrantForm onGrant={grant} busy={mutationPending} />
                </>
              )}
            </section>
          </>
        )}
      </div>
    </main>
  );
}

function PickerSkeleton() {
  return (
    <div role="status" aria-busy="true" data-testid="role-admin-picker-loading">
      <span className="ads-visually-hidden">Loading sub-apps…</span>
      <div className="ads-skeleton ads-skeleton--text" />
      <div className="ads-skeleton ads-skeleton--text" />
    </div>
  );
}

function RolesSkeleton() {
  return (
    <div role="status" aria-busy="true" data-testid="role-admin-roles-loading">
      <span className="ads-visually-hidden">Loading roles…</span>
      <div className="ads-skeleton ads-skeleton--text" />
      <div className="ads-skeleton ads-skeleton--text" />
      <div className="ads-skeleton ads-skeleton--text" />
    </div>
  );
}
