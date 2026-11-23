// Browser-side fetch wrapper for same-origin calls to `/api/...` (the session cookie is HttpOnly).
// Handles the antiforgery header, JSON bodies and ProblemDetails / ValidationProblem parsing.
import { clearCachedState } from './header-state';

export interface CsrfToken {
  headerName: string;
  token: string;
}

/** Field name -> machine error codes, as returned by ASP.NET `ValidationProblem` (`errors`). */
export type FieldErrors = Record<string, string[]>;

export class ApiRequestError extends Error {
  /** HTTP status; 0 when the request never got an answer (offline, DNS...). */
  readonly status: number;
  /** Stable machine code from the ProblemDetails `code` extension (e.g. `invalid_credentials`). */
  readonly code: string | undefined;
  readonly errors: FieldErrors;
  /** Login only: the API asks for an ALTCHA solution from now on. */
  readonly altchaRequired: boolean;
  /** Seconds from `Retry-After` on 429, when present. */
  readonly retryAfter: number | undefined;

  constructor(
    status: number,
    init: {
      message?: string | undefined;
      code?: string | undefined;
      errors?: FieldErrors | undefined;
      altchaRequired?: boolean | undefined;
      retryAfter?: number | undefined;
    } = {},
  ) {
    super(init.message ?? `HTTP ${status}`);
    this.name = 'ApiRequestError';
    this.status = status;
    this.code = init.code;
    this.errors = init.errors ?? {};
    this.altchaRequired = init.altchaRequired ?? false;
    this.retryAfter = init.retryAfter;
  }

  get isUnauthorized(): boolean {
    return this.status === 401;
  }
  get isRateLimited(): boolean {
    return this.status === 429;
  }
  get isNetwork(): boolean {
    return this.status === 0;
  }
}

const MUTATING = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** Normalises the `errors` object of a ValidationProblem into `{ field: code[] }` (field keys lower-camel). */
export function parseValidationErrors(value: unknown): FieldErrors {
  if (!isRecord(value)) return {};
  const out: FieldErrors = {};
  for (const [key, list] of Object.entries(value)) {
    if (!Array.isArray(list)) continue;
    const codes = list.filter((x): x is string => typeof x === 'string');
    if (codes.length === 0) continue;
    out[key.length > 0 ? key.charAt(0).toLowerCase() + key.slice(1) : key] = codes;
  }
  return out;
}

function parseRetryAfter(header: string | null): number | undefined {
  if (!header) return undefined;
  const seconds = Number(header);
  return Number.isFinite(seconds) && seconds >= 0 ? seconds : undefined;
}

/** Builds the error for a non-2xx response. */
export async function toRequestError(response: Response): Promise<ApiRequestError> {
  let body: unknown;
  try {
    body = await response.json();
  } catch {
    body = undefined;
  }
  const retryAfter = parseRetryAfter(response.headers.get('retry-after'));
  if (!isRecord(body)) return new ApiRequestError(response.status, { retryAfter });
  return new ApiRequestError(response.status, {
    message: typeof body.title === 'string' ? body.title : undefined,
    code: typeof body.code === 'string' ? body.code : undefined,
    errors: parseValidationErrors(body.errors),
    altchaRequired: body.altchaRequired === true,
    retryAfter,
  });
}

export interface RequestOptions {
  signal?: AbortSignal | undefined;
}

export interface HttpClient {
  get<T>(path: string, options?: RequestOptions): Promise<T>;
  post<T = void>(path: string, body?: unknown, options?: RequestOptions): Promise<T>;
  put<T = void>(path: string, body?: unknown, options?: RequestOptions): Promise<T>;
  del<T = void>(path: string, options?: RequestOptions): Promise<T>;
  /** Forget the cached antiforgery token (call after login/logout: the token is bound to the user). Also clears the cached header state. */
  resetCsrf(): void;
}

export function createHttpClient(
  fetchImpl: typeof fetch = (...args) => fetch(...args),
): HttpClient {
  let csrf: Promise<CsrfToken> | null = null;

  const loadCsrf = (): Promise<CsrfToken> => {
    csrf ??= (async () => {
      const response = await fetchImpl('/api/auth/csrf', {
        credentials: 'same-origin',
        headers: { accept: 'application/json' },
      });
      if (!response.ok) throw await toRequestError(response);
      const data: unknown = await response.json();
      if (
        !isRecord(data) ||
        typeof data.headerName !== 'string' ||
        typeof data.token !== 'string'
      ) {
        throw new ApiRequestError(response.status, { message: 'Invalid CSRF response' });
      }
      return { headerName: data.headerName, token: data.token };
    })().catch((error: unknown) => {
      csrf = null;
      throw error;
    });
    return csrf;
  };

  async function send(
    method: string,
    path: string,
    body: unknown,
    signal: AbortSignal | undefined,
    retry: boolean,
  ): Promise<unknown> {
    const headers: Record<string, string> = { accept: 'application/json' };
    if (body !== undefined) headers['content-type'] = 'application/json';
    const mutating = MUTATING.has(method);
    if (mutating) {
      const token = await loadCsrf();
      headers[token.headerName] = token.token;
    }

    let response: Response;
    try {
      response = await fetchImpl(path, {
        method,
        headers,
        credentials: 'same-origin',
        body: body === undefined ? null : JSON.stringify(body),
        signal: signal ?? null,
      });
    } catch (error) {
      if (error instanceof DOMException && error.name === 'AbortError') throw error;
      throw new ApiRequestError(0, { message: 'Network error' });
    }

    if (response.ok) {
      if (response.status === 204) return undefined;
      const text = await response.text();
      return text ? (JSON.parse(text) as unknown) : undefined;
    }

    const error = await toRequestError(response);
    // Antiforgery failure: the API answers 403 `csrf_invalid` (a bare 400 from the framework is treated the same).
    // The token may have gone stale (e.g. session changed in another tab): refresh once.
    const csrfRejected =
      (error.status === 403 && error.code === 'csrf_invalid') ||
      (error.status === 400 && !error.code && Object.keys(error.errors).length === 0);
    if (mutating && retry && csrfRejected) {
      csrf = null;
      return send(method, path, body, signal, false);
    }
    throw error;
  }

  return {
    get: <T>(path: string, options?: RequestOptions) =>
      send('GET', path, undefined, options?.signal, false) as Promise<T>,
    post: <T>(path: string, body?: unknown, options?: RequestOptions) =>
      send('POST', path, body, options?.signal, true) as Promise<T>,
    put: <T>(path: string, body?: unknown, options?: RequestOptions) =>
      send('PUT', path, body, options?.signal, true) as Promise<T>,
    del: <T>(path: string, options?: RequestOptions) =>
      send('DELETE', path, undefined, options?.signal, true) as Promise<T>,
    resetCsrf: () => {
      csrf = null;
      // Same moments (login, logout, registration): the header's cached "who is this" is stale too.
      clearCachedState();
    },
  };
}

/** Shared instance for islands. */
export const http: HttpClient = createHttpClient();
