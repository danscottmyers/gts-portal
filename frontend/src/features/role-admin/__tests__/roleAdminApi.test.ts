import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch } from '../../../lib/api';
import { fetchRoles, grantRole, revokeRole } from '../roleAdminApi';

/**
 * roleAdminApi is deliberately thin — these tests pin the URL/method/body
 * contract the screen depends on (including the encoding of userSub into
 * the DELETE path) and that typed ApiErrors propagate untouched for the
 * page's state machine to classify. lib/api's envelope/error behavior is
 * covered by lib/api.test.ts.
 */
vi.mock('../../../lib/api', async (importOriginal) => {
  const actual = await importOriginal<typeof import('../../../lib/api')>();
  return { ...actual, apiFetch: vi.fn() };
});

const apiFetchMock = vi.mocked(apiFetch);

beforeEach(() => {
  apiFetchMock.mockReset();
});

afterEach(() => {
  apiFetchMock.mockReset();
});

describe('roleAdminApi', () => {
  it('fetchRoles requests GET /v1/subapps/{key}/roles', async () => {
    apiFetchMock.mockResolvedValue([] as never);

    await fetchRoles('weather');

    expect(apiFetchMock).toHaveBeenCalledWith('/v1/subapps/weather/roles');
  });

  it('grantRole PUTs the { userSub, role } body to the roles collection', async () => {
    apiFetchMock.mockResolvedValue({ userSub: 'sub-1', role: 'viewer' } as never);

    await grantRole('weather', 'sub-1', 'contributor');

    expect(apiFetchMock).toHaveBeenCalledWith('/v1/subapps/weather/roles', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ userSub: 'sub-1', role: 'contributor' }),
    });
  });

  it('revokeRole DELETEs the encoded userSub path — the ONLY revocation wire (no PUT-null)', async () => {
    apiFetchMock.mockResolvedValue(null as never);

    await revokeRole('weather', 'sub with/specials&=??');

    expect(apiFetchMock).toHaveBeenCalledWith(
      `/v1/subapps/weather/roles/${encodeURIComponent('sub with/specials&=??')}`,
      { method: 'DELETE' },
    );
  });

  it('lets typed ApiErrors propagate for the page to classify', async () => {
    const failure = new ApiError({
      status: 403,
      code: 'AUTH_PERMISSION_DENIED',
      message: "You don't have permission to access this.",
    });
    apiFetchMock.mockRejectedValue(failure);

    await expect(fetchRoles('weather')).rejects.toBe(failure);
  });
});
