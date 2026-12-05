import { expect, type Page } from '@playwright/test'

/** One request: its status, its decision, and the vet check's verdict on every version in the tree. */
export class RequestDetailPage {
  constructor(private readonly page: Page) {}

  get status() {
    return this.page.getByTestId('status')
  }
  get decision() {
    return this.page.getByTestId('decision')
  }
  /** The applications the request's project ships in. */
  get applications() {
    return this.page.getByTestId('application')
  }
  get needsAssessment() {
    return this.page.getByTestId('needs-assessment')
  }

  async goto(id: string) {
    await this.page.goto(`/requests/${id}`)
    await expect(this.status).toBeVisible()
  }

  /** The request id, from the address the page is on. */
  id(): string {
    const match = /\/requests\/([0-9a-f-]{36})/.exec(this.page.url())
    if (!match) throw new Error(`Not on a request page: ${this.page.url()}`)
    return match[1]!
  }

  heading(project: string) {
    return this.page.getByRole('heading', { name: project, level: 1 })
  }

  tier(name: string) {
    return this.page.getByTestId(`tier-${name}`)
  }

  signals(name: string) {
    return this.page.getByTestId(`signals-${name}`)
  }

  advisories(name: string) {
    return this.page.getByTestId(`advisories-${name}`)
  }

  /** The files flock hashed for a version of several files (Maven), folded away until opened. */
  files(name: string) {
    return this.page.getByTestId(`files-${name}`)
  }

  /** The cyber lead's way from a red version to its risk assessment. */
  assessLink(name: string) {
    return this.page.getByTestId(`assess-${name}`)
  }

  /** Opens what changed inside a version since the one before it, and returns the panel. */
  async compare(name: string) {
    await this.page.getByTestId(`compare-${name}`).click()
    const panel = this.page.getByTestId('compare')
    await expect(panel.getByTestId('compare-summary').or(panel.getByTestId('compare-problem'))).toBeVisible()
    return panel
  }
}
