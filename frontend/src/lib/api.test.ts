import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiFetch, setTokenProvider } from './api';

const fetchMock = vi.fn();

beforeEach(() => {
  vi.stubGlobal('fetch', fetchMock);
});

afterEach(() => {
  vi.unstubAllGlobals();
  fetchMock.mockReset();
  setTokenProvider(null);
});

function jsonResponse(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('apiFetch', () => {
  it('unwraps the success envelope and prefixes the /api base', async () => {
    fetchMock.mockResolvedValue(jsonResponse(200, { data: { hello: 'world' }, meta: {} }));

    const data = await apiFetch<{ hello: string }>('/v1/example');

    expect(data).toEqual({ hello: 'world' });
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0][0]).toBe('/api/v1/example');
  });

  it('normalizes bare and already-prefixed paths to the same request', async () => {
    // A Response body can be read once — build a fresh one per call.
    fetchMock.mockImplementation(() => jsonResponse(200, { data: null }));

    await apiFetch('v1/relative');
    await apiFetch('/api/v1/absolute');

    expect(fetchMock.mock.calls[0][0]).toBe('/api/v1/relative');
    expect(fetchMock.mock.calls[1][0]).toBe('/api/v1/absolute');
  });

  it('attaches the bearer token when a token provider is set', async () => {
    setTokenProvider(() => 'token-123');
    fetchMock.mockResolvedValue(jsonResponse(200, { data: null }));

    await apiFetch('/v1/me');

    const headers = new Headers(fetchMock.mock.calls[0][1].headers);
    expect(headers.get('Authorization')).toBe('Bearer token-123');
  });

  it('sends no Authorization header when no token is available', async () => {
    fetchMock.mockResolvedValue(jsonResponse(200, { data: null }));

    await apiFetch('/v1/me');

    const headers = new Headers(fetchMock.mock.calls[0][1].headers);
    expect(headers.get('Authorization')).toBeNull();
  });

  it('passes caller init (method/body) through untouched', async () => {
    fetchMock.mockResolvedValue(jsonResponse(200, { data: null }));

    await apiFetch('/v1/things', { method: 'POST', body: '{"a":1}' });

    const init = fetchMock.mock.calls[0][1] as RequestInit;
    expect(init.method).toBe('POST');
    expect(init.body).toBe('{"a":1}');
  });

  it('throws a typed ApiError from the error envelope', async () => {
    fetchMock.mockResolvedValue(
      jsonResponse(403, {
        error: { code: 'AUTH_PERMISSION_DENIED', message: "You don't have permission to access this." },
        meta: {},
      }),
    );

    const error = await apiFetch('/v1/roles').catch((cause: unknown) => cause);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      status: 403,
      code: 'AUTH_PERMISSION_DENIED',
      message: "You don't have permission to access this.",
    });
  });

  it('carries error envelope details on the ApiError', async () => {
    fetchMock.mockResolvedValue(
      jsonResponse(400, {
        error: { code: 'VALIDATION_ERROR', message: 'Invalid request.', details: { role: 'bad' } },
        meta: {},
      }),
    );

    const error = await apiFetch('/v1/roles').catch((cause: unknown) => cause);

    expect(error).toMatchObject({ status: 400, code: 'VALIDATION_ERROR', details: { role: 'bad' } });
  });

  it('falls back to a safe message when an error response has no envelope', async () => {
    fetchMock.mockResolvedValue(
      new Response('<html>Bad Gateway</html>', {
        status: 502,
        headers: { 'Content-Type': 'text/html' },
      }),
    );

    const error = await apiFetch('/v1/weather/today').catch((cause: unknown) => cause);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      status: 502,
      code: 'HTTP_502',
      message: 'Something went wrong on our end. Please try again.',
    });
  });

  it('maps network failure (fetch rejects) to NETWORK_ERROR with status 0', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'));

    const error = await apiFetch('/v1/me').catch((cause: unknown) => cause);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      status: 0,
      code: 'NETWORK_ERROR',
    });
    expect((error as ApiError).cause).toBeInstanceOf(TypeError);
  });

  it('rejects a 200 response that is not the documented envelope', async () => {
    fetchMock.mockResolvedValue(jsonResponse(200, { unexpected: 'shape' }));

    const error = await apiFetch('/v1/me').catch((cause: unknown) => cause);

    expect(error).toMatchObject({ status: 200, code: 'API_CONTRACT_VIOLATION' });
  });

  it('returns null data for an envelope that explicitly carries data: null', async () => {
    // DELETE .../roles responds with data: null on an idempotent no-op.
    fetchMock.mockResolvedValue(jsonResponse(200, { data: null, meta: {} }));

    const data = await apiFetch<null>('/v1/subapps/weather/roles/abc');

    expect(data).toBeNull();
  });
});
