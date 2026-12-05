import { API_BASE } from "./config";

/** Transport-level failure carrying the HTTP status and the domain error code. */
export class ApiError extends Error {
  readonly status: number;
  readonly code: string | undefined;

  constructor(message: string, status: number, code?: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.code = code;
  }
}

export type TokenProvider = (force?: boolean) => Promise<string>;

export interface ApiOptions {
  method?: string;
  body?: unknown;
  /** Retries once with a refreshed token after a 401. */
  allowRetry?: boolean;
}

function apiUrl(path: string): string {
  return `${API_BASE}${path}`;
}

function problemMessage(body: unknown, status: number): string {
  if (!body || typeof body !== "object") return `HTTP ${status}`;
  const record = body as Record<string, unknown>;
  const detail =
    (typeof record.detail === "string" && record.detail) ||
    (typeof record.title === "string" && record.title) ||
    `HTTP ${status}`;
  return typeof record.code === "string" ? `${record.code}: ${detail}` : detail;
}

async function readBody(response: Response): Promise<unknown> {
  const text = await response.text();
  if (!text) return null;
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return { title: text };
  }
}

/** Sends an authenticated request, refreshing the bearer token once on 401. */
export async function apiFetch(
  path: string,
  getToken: TokenProvider,
  options: ApiOptions = {},
): Promise<Response> {
  const headers: Record<string, string> = { ...(options.body ? { "Content-Type": "application/json" } : {}) };

  const send = async (token: string): Promise<Response> => {
    try {
      return await fetch(apiUrl(path), {
        method: options.method ?? "GET",
        headers: { ...headers, Authorization: `Bearer ${token}` },
        body: options.body === undefined ? undefined : JSON.stringify(options.body),
      });
    } catch (error) {
      throw new ApiError(
        `Network request failed: ${(error as Error).message}`,
        0,
      );
    }
  };

  let response = await send(await getToken());

  if (response.status === 401 && options.allowRetry !== false) {
    try {
      response = await send(await getToken(true));
    } catch {
      throw new ApiError("Your session expired. Please sign in again.", 401);
    }
  }

  return response;
}

/** Sends an authenticated request and unwraps the JSON body. */
export async function apiJson<T>(
  path: string,
  getToken: TokenProvider,
  options: ApiOptions = {},
): Promise<T> {
  const response = await apiFetch(path, getToken, options);
  const body = await readBody(response);

  if (!response.ok) {
    if (response.status === 401) {
      throw new ApiError("Your session expired. Please sign in again.", 401);
    }
    throw new ApiError(problemMessage(body, response.status), response.status, codeOf(body));
  }

  return body as T;
}

function codeOf(body: unknown): string | undefined {
  if (body && typeof body === "object" && "code" in body) {
    const code = (body as Record<string, unknown>).code;
    return typeof code === "string" ? code : undefined;
  }
  return undefined;
}
