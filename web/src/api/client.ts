/** An RFC 9457 problem from the flock API, with the trace id to quote when reporting it. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly title: string,
    readonly detail?: string,
    readonly type?: string,
    readonly traceId?: string,
  ) {
    super(detail ? `${title}: ${detail}` : title)
    this.name = 'ApiError'
  }
}

export type TokenSource = () => Promise<string | null>

export interface Api {
  get<T>(path: string): Promise<T>
  /** A body that isn't JSON, such as the audit trail as CSV. */
  text(path: string): Promise<string>
  post<T>(path: string, body?: unknown): Promise<T>
  put<T>(path: string, body: unknown): Promise<T>
  delete(path: string): Promise<void>
}

/** Calls the flock API, sending the signed-in person's token and turning problems into {@link ApiError}. */
export function createApi(token: TokenSource, fetchImpl: typeof fetch = (...args) => fetch(...args)): Api {
  async function send(method: string, path: string, body?: unknown): Promise<Response> {
    const headers: Record<string, string> = { Accept: 'application/json' }
    const accessToken = await token()
    if (accessToken) headers.Authorization = `Bearer ${accessToken}`
    const init: RequestInit = { method, headers }
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json'
      init.body = JSON.stringify(body)
    }

    const response = await fetchImpl(path, init)
    if (!response.ok) throw await toApiError(response)
    return response
  }

  return {
    async get<T>(path: string): Promise<T> {
      const response = await send('GET', path)
      // 204: there's nothing yet, such as a head count that hasn't run.
      return (response.status === 204 ? null : await response.json()) as T
    },
    async text(path: string): Promise<string> {
      return await (await send('GET', path)).text()
    },
    async post<T>(path: string, body?: unknown): Promise<T> {
      return (await (await send('POST', path, body ?? {})).json()) as T
    },
    async put<T>(path: string, body: unknown): Promise<T> {
      return (await (await send('PUT', path, body)).json()) as T
    },
    async delete(path: string): Promise<void> {
      await send('DELETE', path)
    },
  }
}

async function toApiError(response: Response): Promise<ApiError> {
  const fallback = response.status === 401 ? 'Sign-in needed' : response.status === 403 ? 'Not allowed' : 'Request failed'
  try {
    const problem = (await response.json()) as { title?: string; detail?: string; type?: string; traceId?: string }
    return new ApiError(response.status, problem.title ?? fallback, problem.detail, problem.type, problem.traceId)
  } catch {
    return new ApiError(response.status, fallback)
  }
}

/** A one-line explanation of a failed call, with the trace id to quote. */
export function describeError(error: unknown): string {
  if (error instanceof ApiError) return `${error.message}${error.traceId ? ` (trace ${error.traceId})` : ''}`
  return 'flock could not be reached.'
}
