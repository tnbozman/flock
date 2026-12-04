import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import Select from 'primevue/select'
import RequestsView from './RequestsView.vue'
import { useAuth } from '../auth/useAuth'
import { fakeFetch, problem, render } from '../testing/fakeFetch'
import { detail, group, summary } from '../testing/samples'
import type { FlockRole, Permission, TeamRef } from '../api/types'

const lockfile = JSON.stringify({ lockfileVersion: 3, packages: { '': { dependencies: { 'left-pad': '^1.3.0' } } } })

function signIn(roles: FlockRole[], permissions: Permission[], teams: TeamRef[] = []) {
  useAuth().profile.value = { id: '1', displayName: 'Dana Dev', provider: 'keycloak', roles, permissions, warnings: [], teams }
}

const payments: TeamRef = { id: 'team-payments', name: 'Payments' }
const platform: TeamRef = { id: 'team-platform', name: 'Platform' }

async function fillIn(wrapper: Awaited<ReturnType<typeof render>>['wrapper']) {
  await wrapper.find('#project').setValue('payments-web')
  await wrapper.find('#justification').setValue('Pads the receipts.')
  await wrapper.find('#lockfile-text').setValue(lockfile)
}

describe('requests', () => {
  beforeEach(() => signIn(['flock.developer'], ['flock.read', 'flock.request']))
  afterEach(() => {
    vi.unstubAllGlobals()
    useAuth().profile.value = null
  })

  it("lists the person's own requests", async () => {
    fakeFetch({ 'GET /api/v1/requests?mine=true': [summary()] })
    const { wrapper } = await render(RequestsView)

    expect(wrapper.find('[data-test=requests]').text()).toContain('payments-web')
    expect(wrapper.find('[data-test=requests]').text()).toContain('Waiting for review')
    wrapper.unmount()
  })

  it('shows the applications a request\'s project ships in', async () => {
    fakeFetch({
      'GET /api/v1/requests?mine=true': [summary()],
      'GET /api/v1/groups': [group('pay', { name: 'Payments', projects: ['payments-web'] }), group('other', { projects: ['elsewhere'] })],
    })
    const { wrapper } = await render(RequestsView)

    expect(wrapper.findAll('[data-test=application]').map((t) => t.text())).toEqual(['Payments'])
    wrapper.unmount()
  })

  it('sends a lockfile for review and opens the request', async () => {
    const created = detail()
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': created })
    const { wrapper, router } = await render(RequestsView)

    await wrapper.find('#project').setValue('payments-web')
    await wrapper.find('#justification').setValue('Pads the receipts.')
    await wrapper.find('#lockfile-text').setValue(lockfile)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
      ecosystem: 'npm',
      project: 'payments-web',
      justification: 'Pads the receipts.',
      lockfile,
    })
    expect(router.currentRoute.value.path).toBe(`/requests/${created.summary.id}`)
    wrapper.unmount()
  })

  it('sends a hashed requirements.txt for PyPI', async () => {
    const created = detail()
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': created })
    const { wrapper } = await render(RequestsView)
    const requirements = 'six==1.17.0 \\\n    --hash=sha256:4721f391ed90541fddacab5acf947aa0d3dc7d27b2e1e8eda2be8970586c3274\n'

    const pypi = wrapper.findAll('[data-test=ecosystem] button').find((b) => b.text() === 'PyPI')!
    await pypi.trigger('click')
    expect(wrapper.find('label[for=lockfile]').text()).toBe('requirements.txt')
    expect(wrapper.find('[data-test=how]').text()).toContain('--generate-hashes')

    await wrapper.find('#project').setValue('data-jobs')
    await wrapper.find('#justification').setValue('Python 2 and 3 compatibility.')
    await wrapper.find('#lockfile-text').setValue(requirements)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({
      ecosystem: 'pypi',
      project: 'data-jobs',
      justification: 'Python 2 and 3 compatibility.',
      lockfile: requirements,
    })
    wrapper.unmount()
  })

  it('asks for everything before sending', async () => {
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [] })
    const { wrapper } = await render(RequestsView)

    await wrapper.find('form').trigger('submit')

    expect(wrapper.find('[data-test=problem]').text()).toContain('package-lock.json')
    expect(calls.filter((c) => c.method === 'POST')).toEqual([])
    wrapper.unmount()
  })

  it('shows why flock turned the lockfile away', async () => {
    fakeFetch({
      'GET /api/v1/requests?mine=true': [],
      'POST /api/v1/requests': problem(400, 'Request not accepted', 'This is a lockfile v1. Use npm 7 or later.'),
    })
    const { wrapper } = await render(RequestsView)

    await wrapper.find('#project').setValue('old-app')
    await wrapper.find('#justification').setValue('Legacy.')
    await wrapper.find('#lockfile-text').setValue('{}')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[data-test=problem]').text()).toContain('npm 7')
    wrapper.unmount()
  })

  it('hides the form from people who cannot request, such as cyber leads', async () => {
    signIn(['flock.cyber-lead'], ['flock.assess', 'flock.read'])
    fakeFetch({ 'GET /api/v1/requests?mine=true': [] })
    const { wrapper } = await render(RequestsView)

    expect(wrapper.find('form').exists()).toBe(false)
    wrapper.unmount()
  })

  it('sends a packages.lock.json for NuGet', async () => {
    const created = detail()
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': created })
    const { wrapper } = await render(RequestsView)

    const nuget = wrapper.findAll('[data-test=ecosystem] button').find((b) => b.text() === 'NuGet')!
    await nuget.trigger('click')
    expect(wrapper.find('label[for=lockfile]').text()).toBe('packages.lock.json')
    expect(wrapper.find('[data-test=how]').text()).toContain('dotnet restore --use-lock-file')

    await fillIn(wrapper)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect((calls.find((c) => c.method === 'POST')?.body as { ecosystem: string }).ecosystem).toBe('nuget')
    wrapper.unmount()
  })

  it('asks Maven and Gradle builds for what they downloaded', async () => {
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': detail() })
    const { wrapper } = await render(RequestsView)

    await wrapper.findAll('[data-test=ecosystem] button').find((b) => b.text() === 'Maven')!.trigger('click')
    expect(wrapper.find('[data-test=how]').text()).toContain('--write-verification-metadata sha256')
    expect(wrapper.find('[data-test=how]').text()).toContain('-Dmaven.repo.local=.flock-m2')

    await fillIn(wrapper)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect((calls.find((c) => c.method === 'POST')?.body as { ecosystem: string }).ecosystem).toBe('maven')
    wrapper.unmount()
  })

  it('sends a list of images pinned by digest', async () => {
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': detail() })
    const { wrapper } = await render(RequestsView)

    await wrapper.findAll('[data-test=ecosystem] button').find((b) => b.text() === 'Images')!.trigger('click')
    expect(wrapper.find('label[for=lockfile]').text()).toBe('Image list')
    expect(wrapper.find('[data-test=how]').text()).toContain('pins each image by digest')

    await fillIn(wrapper)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect((calls.find((c) => c.method === 'POST')?.body as { ecosystem: string }).ecosystem).toBe('oci')
    wrapper.unmount()
  })

  it("says a request is for the person's one team, and lists each request's team", async () => {
    signIn(['flock.developer'], ['flock.read', 'flock.request'], [payments])
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [summary({ teamName: 'Payments' })], 'POST /api/v1/requests': detail() })
    const { wrapper } = await render(RequestsView)

    expect(wrapper.find('[data-test=team-note]').text()).toContain('Payments')
    expect(wrapper.find('[data-test=team]').exists()).toBe(false)
    expect(wrapper.find('[data-test=requests]').text()).toContain('Payments')

    await fillIn(wrapper)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find((c) => c.method === 'POST')?.body).not.toHaveProperty('teamId')
    wrapper.unmount()
  })

  it('asks someone in several teams which one the request is for', async () => {
    signIn(['flock.developer'], ['flock.read', 'flock.request'], [payments, platform])
    const calls = fakeFetch({ 'GET /api/v1/requests?mine=true': [], 'POST /api/v1/requests': detail() })
    const { wrapper } = await render(RequestsView)

    await fillIn(wrapper)
    await wrapper.find('form').trigger('submit')
    expect(wrapper.find('[data-test=problem]').text()).toContain('which of your teams')
    expect(calls.filter((c) => c.method === 'POST')).toEqual([])

    wrapper.findComponent(Select).vm.$emit('update:modelValue', platform.id)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ teamId: platform.id })
    wrapper.unmount()
  })
})
