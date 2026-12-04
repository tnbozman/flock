import { randomUUID } from 'node:crypto'
import { fetchWithToken } from '../support/flock-api'
import { expect, people, test } from '../support/fixtures'

// Agents advise, people decide (sprint 15). A developer makes a token for their assistant; the assistant
// adds a note to a request; the team lead sees it, labelled as an agent's, and still makes the decision.
test.describe('an agent advises on a request', () => {
  test("a developer's agent adds a note the team lead sees, and the agent can't approve", async ({ signIn, seed, request }) => {
    const chart = await seed.version('agent-chart')
    const project = seed.project('agent-notes')
    const pending = await seed.pendingRequest(project, [chart])
    const name = `assistant ${randomUUID().slice(0, 8)}`

    const dana = await signIn(people.developer)
    await dana.tokens.goto()
    const token = await dana.tokens.createForAgent(name, ['note'])
    await expect(dana.tokens.row(name).getByTestId('agent-token')).toBeVisible()

    const text = `Small package, one maintainer, no install scripts (${randomUUID().slice(0, 8)}).`
    const added = await fetchWithToken(request, token, 'POST', '/api/v1/notes', { requestId: pending.summary.id, text, idempotencyKey: 'journey-1' })
    expect(added.status).toBe(201)
    // An agent never decides: approving is refused to its token, whatever the person behind it holds.
    expect((await fetchWithToken(request, token, 'POST', `/api/v1/review/${pending.summary.id}/approve`, { reason: 'Looks fine.' })).status).toBe(403)

    const lee = await signIn(people.teamLead)
    await lee.review.goto()
    await lee.review.select(project)
    const note = lee.review.notes.filter({ hasText: text })
    await expect(note.getByTestId('agent-label')).toBeVisible()
    await expect(note.getByTestId('note-author')).toContainText(name)
    await lee.review.approve(project, 'Read the agent note; agreed.')
  })
})
