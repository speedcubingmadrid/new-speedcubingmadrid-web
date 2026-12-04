import { describe, expect, it, vi } from 'vitest';
import { ApiRequestError, createHttpClient, parseValidationErrors } from './http';

interface Call {
  url: string;
  init: RequestInit;
}

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

function setup(handler: (call: Call) => Response) {
  const calls: Call[] = [];
  const fetchMock = vi.fn((url: string, init: RequestInit = {}) => {
    const call = { url, init };
    calls.push(call);
    return Promise.resolve(handler(call));
  });
  return { calls, client: createHttpClient(fetchMock as unknown as typeof fetch) };
}

const csrfResponse = () => json({ headerName: 'X-CSRF', token: 'tok' });
const csrfCalls = (calls: Call[]) => calls.filter((c) => c.url === '/api/auth/csrf');

describe('http client', () => {
  it('GET does not fetch a CSRF token and sends same-origin credentials', async () => {
    const { calls, client } = setup(() => json({ id: 1 }));
    expect(await client.get('/api/me')).toEqual({ id: 1 });
    expect(calls).toHaveLength(1);
    expect(calls[0]!.init.credentials).toBe('same-origin');
  });

  it('mutations fetch the token once and send it in the header', async () => {
    const { calls, client } = setup((c) =>
      c.url === '/api/auth/csrf' ? csrfResponse() : new Response(null, { status: 204 }),
    );
    await client.put('/api/me/account', { a: 1 });
    await client.put('/api/me/account', { a: 2 });
    expect(csrfCalls(calls)).toHaveLength(1);
    const put = calls.find((c) => c.url === '/api/me/account')!;
    expect((put.init.headers as Record<string, string>)['X-CSRF']).toBe('tok');
    expect(put.init.body).toBe('{"a":1}');
  });

  it('resetCsrf forces a new token', async () => {
    const { calls, client } = setup((c) =>
      c.url === '/api/auth/csrf' ? csrfResponse() : new Response(null, { status: 204 }),
    );
    await client.post('/api/auth/logout');
    client.resetCsrf();
    await client.post('/api/auth/logout');
    expect(csrfCalls(calls)).toHaveLength(2);
  });

  it('retries once on a bare 400 with a fresh token', async () => {
    let posts = 0;
    const { calls, client } = setup((c) => {
      if (c.url === '/api/auth/csrf') return csrfResponse();
      posts++;
      return posts === 1 ? new Response(null, { status: 400 }) : json({ ok: true });
    });
    expect(await client.post('/api/x', {})).toEqual({ ok: true });
    expect(csrfCalls(calls)).toHaveLength(2);
  });

  it('retries once on 403 csrf_invalid with a fresh token', async () => {
    let posts = 0;
    const { calls, client } = setup((c) => {
      if (c.url === '/api/auth/csrf') return csrfResponse();
      posts++;
      return posts === 1 ? json({ code: 'csrf_invalid' }, 403) : json({ ok: true });
    });
    expect(await client.post('/api/x', {})).toEqual({ ok: true });
    expect(csrfCalls(calls)).toHaveLength(2);
  });

  it('does not retry a 400 that carries validation errors', async () => {
    const { calls, client } = setup((c) =>
      c.url === '/api/auth/csrf'
        ? csrfResponse()
        : json({ errors: { Email: ['email_invalid'] } }, 400),
    );
    const error = await client.post('/api/x', {}).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiRequestError);
    expect((error as ApiRequestError).errors).toEqual({ email: ['email_invalid'] });
    expect(calls.filter((c) => c.url === '/api/x')).toHaveLength(1);
  });

  it('parses ProblemDetails code, altchaRequired and 401', async () => {
    const { client } = setup((c) =>
      c.url === '/api/auth/csrf'
        ? csrfResponse()
        : json({ title: 'Mal', code: 'invalid_credentials', altchaRequired: true }, 401),
    );
    const error = (await client
      .post('/api/auth/login', {})
      .catch((e: unknown) => e)) as ApiRequestError;
    expect(error.status).toBe(401);
    expect(error.isUnauthorized).toBe(true);
    expect(error.code).toBe('invalid_credentials');
    expect(error.altchaRequired).toBe(true);
  });

  it('reports 429 with Retry-After', async () => {
    const { client } = setup(
      () => new Response(null, { status: 429, headers: { 'retry-after': '30' } }),
    );
    const error = (await client.get('/api/x').catch((e: unknown) => e)) as ApiRequestError;
    expect(error.isRateLimited).toBe(true);
    expect(error.retryAfter).toBe(30);
  });

  it('maps network failures to status 0', async () => {
    const client = createHttpClient((() =>
      Promise.reject(new TypeError('failed'))) as unknown as typeof fetch);
    const error = (await client.get('/api/x').catch((e: unknown) => e)) as ApiRequestError;
    expect(error.isNetwork).toBe(true);
  });

  it('handles empty 200 bodies', async () => {
    const { client } = setup(() => new Response('', { status: 200 }));
    expect(await client.get('/api/x')).toBeUndefined();
  });
});

describe('parseValidationErrors', () => {
  it('lower-camels keys and drops junk', () => {
    expect(
      parseValidationErrors({ NewPassword: ['password_too_short', 3], x: 'no', y: [] }),
    ).toEqual({
      newPassword: ['password_too_short'],
    });
    expect(parseValidationErrors(null)).toEqual({});
  });
});
