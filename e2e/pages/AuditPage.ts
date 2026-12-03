import { expect, type Page } from '@playwright/test'

/** The audit trail: who did what in flock, for cyber leads and admins. */
export class AuditPage {
  constructor(private readonly page: Page) {}

  get entries() {
    return this.page.getByTestId('entry')
  }

  async goto() {
    await this.page.goto('/audit')
    await expect(this.page.getByRole('heading', { name: 'Audit trail', level: 1 })).toBeVisible()
  }

  /** Shows only what happened to one subject: a request id or a package URL. */
  async about(subject: string) {
    await this.page.getByLabel('About').fill(subject)
    await this.page.getByRole('button', { name: 'Show' }).click()
  }

  entry(type: string) {
    return this.page.locator(`[data-test=entry][data-type="${type}"]`)
  }
}
