// Server-side API helper. Only call from Astro frontmatter / endpoints (never the browser).
// TODO: replace with the client generated from the API OpenAPI document (@hey-api/openapi-ts).

const DEFAULT_TIMEOUT_MS = 5000;

export class ApiError extends Error {
  readonly status: number | null;

  constructor(message: string, status: number | null, options?: ErrorOptions) {
    super(message, options);
    this.name = 'ApiError';
    this.status = status;
  }
}

export interface ApiRequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
  body?: unknown;
  headers?: Record<string, string>;
  timeoutMs?: number;
}

export function apiBaseUrl(): string {
  return (process.env.API_INTERNAL_URL ?? 'http://localhost:8080').replace(/\/+$/, '');
}

/** Fetches JSON from the internal API. Throws ApiError on network error, timeout or non-2xx. */
export async function apiFetch<T>(path: string, options: ApiRequestOptions = {}): Promise<T> {
  const { method = 'GET', body, headers = {}, timeoutMs = DEFAULT_TIMEOUT_MS } = options;
  const url = `${apiBaseUrl()}${path.startsWith('/') ? path : `/${path}`}`;

  let response: Response;
  try {
    response = await fetch(url, {
      method,
      headers: {
        accept: 'application/json',
        ...(body === undefined ? {} : { 'content-type': 'application/json' }),
        ...headers,
      },
      body: body === undefined ? null : JSON.stringify(body),
      signal: AbortSignal.timeout(timeoutMs),
    });
  } catch (error) {
    const timedOut = error instanceof DOMException && error.name === 'TimeoutError';
    throw new ApiError(timedOut ? `API timeout after ${timeoutMs} ms` : 'API unreachable', null, {
      cause: error,
    });
  }

  if (!response.ok) {
    throw new ApiError(`API responded ${response.status} for ${method} ${path}`, response.status);
  }
  if (response.status === 204) return undefined as T;

  try {
    return (await response.json()) as T;
  } catch (error) {
    throw new ApiError('API returned invalid JSON', response.status, { cause: error });
  }
}
