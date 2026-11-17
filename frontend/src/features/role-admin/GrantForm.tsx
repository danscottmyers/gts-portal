import { useId, useState, type FormEvent } from 'react';
import type { PortalRole } from '../../lib/permissions';
import { ROLE_LABELS } from '../registry';
import { MAX_USER_SUB_LENGTH } from './roleAdminApi';

/**
 * The grant form (design §8): a labeled User ID input, a role radio group
 * and a primary submit. It owns ONLY form-level concerns — client-side
 * validation and the control state; the caller owns the mutation and its
 * optimistic mechanics.
 *
 * Named GrantForm, not the plan sketch's "UserPicker": this component
 * grants a role to an identifier, it does not PICK anything — the screen's
 * picker is the sub-app selector above it (RoleAdminPage), and two
 * "pickers" on one screen would be one name too many.
 *
 * The User ID is deliberately labeled as the Keycloak `sub` claim, and the
 * helper text spells out WHY (a username would create a grant row that
 * never matches the target's token) — this is the recorded contract and the
 * single easiest way to lose a grant silently, so the screen must make it
 * unambiguous.
 *
 * Validation mirrors the server's PUT rules client-side (blank → required;
 * > 64 chars → too long) so an invalid submit never reaches the network —
 * the client-side check runs first and short-circuits with an inline error.
 * `onGrant` resolves to `true` when the grant settled successfully; the
 * input clears only then, so a failure keeps the text for a retry. While
 * `busy`, the submit short-circuits — the second belt behind the disabled
 * button for mutation serialization (Enter-key implicit submission
 * included).
 */

const ROLE_CHOICES: readonly PortalRole[] = ['admin', 'contributor', 'viewer'];

interface GrantFormProps {
  /** Submit a validated grant; resolves true on success, false on failure
      (the caller renders the failure surface — toast/rollback). */
  onGrant: (userSub: string, role: PortalRole) => Promise<boolean>;
  /** True while a mutation is in flight — the submit button disables and
      the submit handler short-circuits. */
  busy: boolean;
}

export function GrantForm({ onGrant, busy }: GrantFormProps) {
  const [userSub, setUserSub] = useState('');
  const [role, setRole] = useState<PortalRole>('viewer');
  const [validationError, setValidationError] = useState<string | null>(null);

  const inputId = useId();
  const helperId = `${inputId}-helper`;
  const errorId = `${inputId}-error`;

  const submit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    // Serialization backstop: no second onGrant while one is in flight —
    // the page's mutationPending early-return is the first belt, this is
    // the second (covers a submit event reaching the form by any path).
    if (busy) return;
    const trimmed = userSub.trim();
    if (trimmed.length === 0) {
      setValidationError("Enter the user's Keycloak sub claim.");
      return;
    }
    if (trimmed.length > MAX_USER_SUB_LENGTH) {
      setValidationError(`User ID must be ${MAX_USER_SUB_LENGTH} characters or fewer.`);
      return;
    }
    setValidationError(null);
    void onGrant(trimmed, role).then((settled) => {
      // Clear the input only on a settled grant — a failure keeps the text
      // for a retry. The role choice stays where the admin left it.
      if (settled) setUserSub('');
    });
  };

  return (
    <form className="ads-role-admin__form" onSubmit={submit} noValidate data-testid="role-admin-grant-form">
      <div className="ads-role-admin__field">
        <label className="ads-role-admin__label" htmlFor={inputId}>
          User ID (Keycloak sub claim)
        </label>
        <input
          id={inputId}
          type="text"
          className="ads-combobox__input"
          value={userSub}
          onChange={(event) => {
            setUserSub(event.target.value);
            // Typing clears a stale validation error — re-checked on submit.
            setValidationError(null);
          }}
          aria-invalid={validationError !== null || undefined}
          aria-required="true"
          aria-describedby={validationError !== null ? `${helperId} ${errorId}` : helperId}
          autoComplete="off"
          spellCheck={false}
        />
        <p id={helperId} className="ads-text ads-text--sm ads-text--muted">
          Paste the user's Keycloak "sub" claim value from the Keycloak admin
          console — not their username. A username would create a grant that
          never matches the user's token, so it would never apply.
        </p>
        {validationError !== null && (
          <p id={errorId} className="ads-text ads-text--sm ads-text--error" role="alert">
            {validationError}
          </p>
        )}
      </div>

      <fieldset className="ads-role-admin__role-options">
        <legend className="ads-role-admin__legend">Role</legend>
        {ROLE_CHOICES.map((choice) => (
          <label key={choice} className="ads-role-admin__role-option">
            <input
              type="radio"
              name="role"
              value={choice}
              checked={role === choice}
              onChange={() => setRole(choice)}
            />
            <span className={`ads-role-badge ads-role-badge--${choice}`}>
              {ROLE_LABELS[choice]}
            </span>
          </label>
        ))}
      </fieldset>

      <button
        type="submit"
        className="ads-btn ads-btn--primary"
        disabled={busy || undefined}
        aria-busy={busy || undefined}
      >
        Grant role
      </button>
    </form>
  );
}
