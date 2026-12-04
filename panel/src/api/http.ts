// Browser-side fetch wrapper for same-origin calls to `/api/...` (the admin cookie is HttpOnly).
// Handles the antiforgery header (one automatic retry), JSON bodies and ProblemDetails parsing.
// TODO: replace the hand-written client with one generated from the API OpenAPI document (@hey-api/openapi-ts).

export class ApiRequestError extends Error {
  /** HTTP status; 0 when the request never got an answer. */
  readonly status: number;
  /** Stable machine code from the ProblemDetails `code` extension (e.g. `concurrency_conflict`). */
  readonly code: string | undefined;

  constructor(status: number, message?: string, code?: string) {
    super(message ?? `HTTP ${status}`);
    this.name = "ApiRequestError";
    this.status = status;
    this.code = code;
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

export async function toRequestError(
  response: Response,
): Promise<ApiRequestError> {
  let body: unknown;
  try {
    body = await response.json();
  } catch {
    body = undefined;
  }
  if (!isRecord(body)) return new ApiRequestError(response.status);
  const title = typeof body.title === "string" ? body.title : undefined;
  const code = typeof body.code === "string" ? body.code : undefined;
  return new ApiRequestError(response.status, title, code);
}

export interface DownloadResult {
  blob: Blob;
  filename: string | null;
}

export interface HttpClient {
  get<T>(path: string): Promise<T>;
  post<T = void>(path: string, body?: unknown): Promise<T>;
  put<T = void>(path: string, body?: unknown): Promise<T>;
  delete<T = void>(path: string): Promise<T>;
  /** POST of a multipart form (file upload). The browser sets the content type and boundary. */
  postForm<T = void>(path: string, form: FormData): Promise<T>;
  /** POST that returns a file (export). */
  download(path: string, body?: unknown): Promise<DownloadResult>;
  resetCsrf(): void;
}

/** ProblemDetails `code` of the 403 for sensitive actions after a stale sign-in. */
export const REAUTH_REQUIRED = "reauth_required";

const MUTATING = new Set(["POST", "PUT", "PATCH", "DELETE"]);

/** `filename="x.xlsx"` (or RFC 5987 `filename*=`) from a Content-Disposition header. */
export function filenameFromDisposition(header: string | null): string | null {
  if (!header) return null;
  const star = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(header);
  if (star?.[1]) {
    try {
      return decodeURIComponent(star[1].trim().replace(/^"|"$/g, ""));
    } catch {
      /* fall through to the plain form */
    }
  }
  const plain = /filename="?([^";]+)"?/i.exec(header);
  return plain?.[1] ?? null;
}

export function createHttpClient(
  fetchImpl: typeof fetch = (...args) => fetch(...args),
  onUnauthorized: () => void = () => undefined,
  /**
   * Called when the API answers 403 `reauth_required` (sensitive action, sign-in too old). Resolves `true` once the admin
   * re-authenticated: the original request is then sent again, once. `false` (cancelled) rethrows the error.
   */
  onReauthRequired?: () => Promise<boolean>,
): HttpClient {
  let csrf: Promise<{ headerName: string; token: string }> | null = null;

  const loadCsrf = () => {
    csrf ??= (async () => {
      const response = await fetchImpl("/api/admin/csrf", {
        credentials: "same-origin",
        headers: { accept: "application/json" },
      });
      if (!response.ok) throw await toRequestError(response);
      const data: unknown = await response.json();
      if (
        !isRecord(data) ||
        typeof data.headerName !== "string" ||
        typeof data.token !== "string"
      ) {
        throw new ApiRequestError(response.status, "Invalid CSRF response");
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
    retry: boolean,
    reauthRetry = true,
  ): Promise<Response> {
    const headers: Record<string, string> = { accept: "application/json" };
    const isForm = typeof FormData !== "undefined" && body instanceof FormData;
    if (body !== undefined && !isForm)
      headers["content-type"] = "application/json";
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
        credentials: "same-origin",
        body:
          body === undefined
            ? null
            : isForm
              ? (body as FormData)
              : JSON.stringify(body),
      });
    } catch {
      throw new ApiRequestError(0, "Network error");
    }
    if (response.ok) return response;

    const error = await toRequestError(response);
    const csrfRejected =
      (error.status === 403 && error.code === "csrf_invalid") ||
      (error.status === 400 &&
        error.code === undefined &&
        error.message === "HTTP 400");
    if (mutating && retry && csrfRejected) {
      csrf = null;
      return send(method, path, body, false, reauthRetry);
    }
    if (
      reauthRetry &&
      onReauthRequired &&
      error.status === 403 &&
      error.code === REAUTH_REQUIRED
    ) {
      if (await onReauthRequired())
        return send(method, path, body, true, false);
    }
    // The admin session expired (idle 30 min / absolute 8 h): the app goes back to the login gate.
    if (error.status === 401) onUnauthorized();
    throw error;
  }

  async function json<T>(
    method: string,
    path: string,
    body?: unknown,
  ): Promise<T> {
    const response = await send(method, path, body, true);
    if (response.status === 204) return undefined as T;
    const text = await response.text();
    return (text ? JSON.parse(text) : undefined) as T;
  }

  return {
    get: <T>(path: string) => json<T>("GET", path),
    post: <T>(path: string, body?: unknown) => json<T>("POST", path, body),
    put: <T>(path: string, body?: unknown) => json<T>("PUT", path, body),
    delete: <T>(path: string) => json<T>("DELETE", path),
    postForm: <T>(path: string, form: FormData) => json<T>("POST", path, form),
    download: async (path, body) => {
      const response = await send("POST", path, body, true);
      return {
        blob: await response.blob(),
        filename: filenameFromDisposition(
          response.headers.get("content-disposition"),
        ),
      };
    },
    resetCsrf: () => {
      csrf = null;
    },
  };
}
