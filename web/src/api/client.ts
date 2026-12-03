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
}

/** Calls the flock API, sending the signed-in person's token and turning problems into {@link ApiError}. */
export function createApi(token: TokenSource, fetchImpl: typeof fetch = (...args) => fetch(...args)): Api {
  return {
    async get<T>(path: string): Promise<T> {
      const headers: Record<string, string> = { Accept: 'application/json' }
      const accessToken = await token()
      if (accessToken) headers.Authorization = `Bearer ${accessToken}`

      const response = await fetchImpl(path, { headers })
      if (response.ok) return (await response.json()) as T
      throw await toApiError(response)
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
