import { UserManager, WebStorageStateStore } from 'oidc-client-ts';
import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  createUserManager,
  createUserManagerSettings,
  fetchRuntimeOidcConfig,
  loadOidcConfig,
  type OidcConfig,
} from './oidc';

/**
 * The OIDC boot seam. The UserManager is no longer a module singleton built
 * from build-time env: AuthProvider resolves the config at RUNTIME (the
 * public /api/v1/config endpoint first — P6M serves every environment from
 * one image digest, so nothing environment-specific may be baked) and builds
 * the manager from the resolved values. These tests pin the settings shape
 * and the config precedence.
 */

const DEV_CONFIG: OidcConfig = {
  authority: 'http://localhost:8080/realms/gts-portal-dev',
  clientId: 'gts-portal',
};

/** The envelope the backend's /api/v1/config answers with. */
function configEnvelope(config: OidcConfig): string {
  return JSON.stringify({
    data: { authority: config.authority, clientId: config.clientId },
    meta: { timestamp: '2026-12-01T00:00:00.000Z', version: 'v1', requestId: 'req_test' },
  });
}

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('createUserManagerSettings', () => {
  it('builds the redirect-only PKCE code-flow settings from the resolved config', () => {
    const settings = createUserManagerSettings(DEV_CONFIG);

    expect(settings.authority).toBe('http://localhost:8080/realms/gts-portal-dev');
    expect(settings.client_id).toBe('gts-portal');
    // Authorization-code flow with PKCE (S256 is oidc-client-ts's code-flow
    // default; disablePKCE stays false) — never the implicit flow.
    expect(settings.response_type).toBe('code');
    expect(settings.scope).toBe('openid profile email');
    // Both the sign-in round trip and the silent renew land on /callback.
    expect(settings.redirect_uri).toMatch(/\/callback$/);
    expect(settings.silent_redirect_uri).toMatch(/\/callback$/);
    // Session-scoped tokens + proactive renew (lib/api.ts's 401 semantics
    // depend on BOTH).
    expect(settings.automaticSilentRenew).toBe(true);
    expect(settings.userStore).toBeInstanceOf(WebStorageStateStore);
    expect(settings.post_logout_redirect_uri).toBe(window.location.origin);
  });

  it('builds a UserManager from the settings (the values come from the resolved config, not build-time env)', () => {
    // Env deliberately stubbed AWAY to prove the config argument is the
    // single source: with no VITE_* values present the manager still carries
    // the runtime-resolved authority.
    vi.stubEnv('VITE_OIDC_AUTHORITY', '');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', '');

    const manager = createUserManager(DEV_CONFIG);

    expect(manager).toBeInstanceOf(UserManager);
    expect(manager.settings.authority).toBe(DEV_CONFIG.authority);
    expect(manager.settings.client_id).toBe(DEV_CONFIG.clientId);
  });
});

describe('fetchRuntimeOidcConfig', () => {
  it('unwraps the /api/v1/config envelope into the config', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response(configEnvelope(DEV_CONFIG), { status: 200 })),
    );

    await expect(fetchRuntimeOidcConfig()).resolves.toEqual(DEV_CONFIG);
    expect(fetch).toHaveBeenCalledWith('/api/v1/config');
  });

  it('rejects on a non-2xx answer', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response('{"error":{}}', { status: 500 })),
    );

    await expect(fetchRuntimeOidcConfig()).rejects.toThrow('answered 500');
  });

  it('rejects when the envelope carries no config data', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response(JSON.stringify({ data: null }), { status: 200 })),
    );

    await expect(fetchRuntimeOidcConfig()).rejects.toThrow('no authority/clientId');
  });
});

describe('loadOidcConfig precedence', () => {
  it('the runtime endpoint WINS even when env values exist', async () => {
    // Both sources present: the endpoint's values are the environment's
    // truth (one image, per-env config) — env is only ever the fallback.
    vi.stubEnv('VITE_OIDC_AUTHORITY', 'http://env-fallback/realms/env');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', 'env-client');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () =>
        new Response(
          configEnvelope({
            authority: 'http://runtime/realms/runtime',
            clientId: 'runtime-client',
          }),
          { status: 200 },
        ),
      ),
    );

    await expect(loadOidcConfig()).resolves.toEqual({
      authority: 'http://runtime/realms/runtime',
      clientId: 'runtime-client',
    });
  });

  it('falls back to the VITE_* env values when the endpoint is unreachable', async () => {
    // The dev posture: the built bundle keeps working when the API that
    // serves /config is down (vite preview without the API, unit tests).
    vi.stubEnv('VITE_OIDC_AUTHORITY', 'http://localhost:8080/realms/gts-portal-dev');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', 'gts-portal');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('Failed to fetch');
      }),
    );

    await expect(loadOidcConfig()).resolves.toEqual(DEV_CONFIG);
  });

  it('falls back to env when the endpoint answers a server error', async () => {
    vi.stubEnv('VITE_OIDC_AUTHORITY', 'http://localhost:8080/realms/gts-portal-dev');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', 'gts-portal');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response('nope', { status: 503 })),
    );

    await expect(loadOidcConfig()).resolves.toEqual(DEV_CONFIG);
  });

  it('fails LOUDLY when neither the endpoint nor env config exists', async () => {
    // The loud guard, relocated from module-import time to config-resolution
    // time: no silent boot against a blank authority.
    vi.stubEnv('VITE_OIDC_AUTHORITY', '');
    vi.stubEnv('VITE_OIDC_CLIENT_ID', '');
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('Failed to fetch');
      }),
    );

    await expect(loadOidcConfig()).rejects.toThrow('OIDC configuration missing');
  });
});
