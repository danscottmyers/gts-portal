import { UserManager, WebStorageStateStore } from 'oidc-client-ts';
import { afterEach, describe, expect, it, vi } from 'vitest';

/**
 * lib/oidc module bootstrap. The module evaluates its configuration at
 * IMPORT time (env guard, UserManager construction), so every test resets
 * the module registry and imports it fresh under the env it wants.
 */
describe('lib/oidc module bootstrap', () => {
  afterEach(() => {
    vi.unstubAllEnvs();
    vi.resetModules();
  });

  it('builds the redirect-only PKCE code-flow UserManager from env config', async () => {
    // vite.config.ts test.env mirrors .env.development; the fresh import
    // reads those values.
    vi.resetModules();
    const { userManager, userManagerSettings } = await import('./oidc');

    expect(userManager).toBeInstanceOf(UserManager);
    expect(userManagerSettings.authority).toBe(
      'http://localhost:8080/realms/gts-portal-dev',
    );
    expect(userManagerSettings.client_id).toBe('gts-portal');
    // Authorization-code flow with PKCE (S256 is oidc-client-ts's code-flow
    // default; disablePKCE stays false) — never the implicit flow.
    expect(userManagerSettings.response_type).toBe('code');
    expect(userManagerSettings.scope).toBe('openid profile email');
    // Both the sign-in round trip and the silent renew land on /callback.
    expect(userManagerSettings.redirect_uri).toMatch(/\/callback$/);
    expect(userManagerSettings.silent_redirect_uri).toMatch(/\/callback$/);
    // Session-scoped tokens + proactive renew (lib/api.ts's 401 semantics
    // depend on BOTH).
    expect(userManagerSettings.automaticSilentRenew).toBe(true);
    expect(userManagerSettings.userStore).toBeInstanceOf(WebStorageStateStore);
    expect(userManagerSettings.post_logout_redirect_uri).toBe(
      window.location.origin,
    );
  });

  it('throws at boot when the OIDC env config is missing (loud guard)', async () => {
    vi.stubEnv('VITE_OIDC_AUTHORITY', '');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', '');
    vi.resetModules();

    await expect(import('./oidc')).rejects.toThrow('OIDC configuration missing');
  });
});
