import { expect, type Page } from '@playwright/test'

/** Requests: ask for a project's packages with its lockfile, and see past requests. */
export class RequestsPage {
  constructor(private readonly page: Page) {}

  get list() {
    return this.page.getByTestId('requests')
  }
  get problem() {
    return this.page.getByTestId('problem')
  }

  async goto() {
    await this.page.goto('/requests')
    await expect(this.page.getByRole('heading', { name: 'Requests', level: 1 })).toBeVisible()
  }

  /** Fills the form, uploading the lockfile as a file the way a person would, and sends it. */
  async ask(project: string, justification: string, lockfile: string) {
    await this.page.locator('#project').fill(project)
    await this.page.locator('#justification').fill(justification)
    await this.page.locator('#lockfile').setInputFiles({
      name: 'package-lock.json',
      mimeType: 'application/json',
      buffer: Buffer.from(lockfile),
    })
    await expect(this.page.getByTestId('lockfile-name')).toHaveText('package-lock.json')
    await this.page.getByRole('button', { name: 'Send for review' }).click()
  }

  item(project: string) {
    return this.list.getByRole('link').filter({ hasText: project })
  }
}
