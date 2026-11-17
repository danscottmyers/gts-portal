import { ROLE_LABELS } from '../registry';
import type { RoleAssignmentDto } from './roleAdminApi';

/**
 * The assignments list for the selected sub-app (design §8): one row per
 * explicit grant — the `userSub` in a monospace face (it is an opaque
 * Keycloak identifier, not a name), the role as an `ads-role-badge`, and a
 * Revoke button with the two-step confirm.
 *
 * Two-step revoke: the first click ARMS the row (button renames to
 * "Confirm revoke", `aria-pressed` announces the armed state); only the
 * second click fires the DELETE. The armed state lives in the page (one
 * armed row at a time, reset when the list or selection changes) — this
 * component renders it and resets it on Escape, the pinned reset rule.
 *
 * Rows render in the order the server serves (role descending, then
 * userSub ordinal) — no client-side re-sort, so what you see is the wire
 * contract's order.
 */

interface RolesListProps {
  roles: RoleAssignmentDto[];
  /** The armed row's userSub, or null when nothing is armed. */
  confirmUserSub: string | null;
  /** Arm (or move the arm to) a row; null disarms. */
  onArmRevoke: (userSub: string | null) => void;
  /** Fire the DELETE for a row (called on the confirm click). */
  onConfirmRevoke: (userSub: string) => void;
  /** True while a mutation is in flight — revoke buttons disable. */
  busy: boolean;
}

export function RolesList({
  roles,
  confirmUserSub,
  onArmRevoke,
  onConfirmRevoke,
  busy,
}: RolesListProps) {
  if (roles.length === 0) {
    return (
      <p className="ads-text ads-text--secondary" data-testid="role-admin-roles-empty">
        No explicit role assignments — users with the default role still have access.
      </p>
    );
  }

  return (
    <ul className="ads-role-admin__roles">
      {roles.map((assignment) => {
        const armed = assignment.userSub === confirmUserSub;
        return (
          <li
            key={assignment.userSub}
            className="ads-role-admin__role-row"
            data-testid={`role-admin-row-${assignment.userSub}`}
          >
            <code className="ads-role-admin__user-sub">{assignment.userSub}</code>
            <span className={`ads-role-badge ads-role-badge--${assignment.role}`}>
              {ROLE_LABELS[assignment.role]}
            </span>
            <button
              type="button"
              className="ads-btn ads-btn--danger"
              aria-label={
                armed ? `Confirm revoke ${assignment.userSub}` : `Revoke ${assignment.userSub}`
              }
              aria-pressed={armed}
              disabled={busy || undefined}
              onClick={() =>
                armed
                  ? onConfirmRevoke(assignment.userSub)
                  : onArmRevoke(assignment.userSub)
              }
              onKeyDown={(event) => {
                if (event.key === 'Escape' && armed) onArmRevoke(null);
              }}
            >
              {armed ? 'Confirm revoke' : 'Revoke'}
            </button>
          </li>
        );
      })}
    </ul>
  );
}
