import { describe, expect, it, vi } from 'vitest'
import { ApiError, createApi } from './client'

const json = (status: number, body: unknown, type = 'application/json') =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': type } })

describe('api client', () => {
  it('sends the access token', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(json(200, { ok: true }))
    await createApi(async () => 'token-123', fetchImpl).get('/api/v1/me')

    const init = fetchImpl.mock.calls[0]![1] as RequestInit
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer token-123')
  })

  it('sends no token when nobody is signed in', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(json(200, {}))
    await createApi(async () => null, fetchImpl).get('/api/v1/auth/providers')

    const init = fetchImpl.mock.calls[0]![1] as RequestInit
    expect(init.headers).not.toHaveProperty('Authorization')
  })

  it('turns problem details into an ApiError with the trace id', async () => {
    const problem = { title: 'Invalid package URL', detail: 'The purl must look like…', type: 'errors.md#catalogue.invalid-purl', traceId: '00-abc' }
    const fetchImpl = vi.fn().mockResolvedValue(json(400, problem, 'application/problem+json'))

    const error = await createApi(async () => 't', fetchImpl).get('/api/v1/status').catch((e: unknown) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect(error).toMatchObject({ status: 400, title: 'Invalid package URL', traceId: '00-abc' })
  })

  it('still explains a failure with no body', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(new Response(null, { status: 403 }))

    await expect(createApi(async () => 't', fetchImpl).get('/x')).rejects.toMatchObject({ status: 403, title: 'Not allowed' })
  })

  it('posts JSON with the token', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(json(201, { id: 'r1' }))

    const created = await createApi(async () => 't', fetchImpl).post<{ id: string }>('/api/v1/requests', { project: 'web' })

    const init = fetchImpl.mock.calls[0]![1] as RequestInit
    expect(created.id).toBe('r1')
    expect(init.method).toBe('POST')
    expect(init.body).toBe('{"project":"web"}')
    expect((init.headers as Record<string, string>)['Content-Type']).toBe('application/json')
  })

  it('deletes without expecting a body', async () => {
    const fetchImpl = vi.fn().mockResolvedValue(new Response(null, { status: 204 }))

    await createApi(async () => 't', fetchImpl).delete('/api/v1/tokens/1')

    expect((fetchImpl.mock.calls[0]![1] as RequestInit).method).toBe('DELETE')
  })
})
