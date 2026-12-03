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
  async ask(project: string, justification: string, lockfile: string, ecosystem: 'npm' | 'PyPI' | 'Maven' | 'Images' = 'npm') {
    const files = {
      npm: { name: 'package-lock.json', label: 'package-lock.json', mimeType: 'application/json' },
      PyPI: { name: 'requirements.txt', label: 'requirements.txt', mimeType: 'text/plain' },
      Maven: { name: 'maven-inventory.txt', label: 'verification-metadata.xml, gradle.lockfile or pom list', mimeType: 'text/plain' },
      Images: { name: 'Dockerfile', label: 'Image list', mimeType: 'text/plain' },
    }
    const file = files[ecosystem]
    await this.page.getByTestId('ecosystem').getByRole('button', { name: ecosystem, exact: true }).click()
    await expect(this.page.getByText(file.label, { exact: true })).toBeVisible()
    await this.page.locator('#project').fill(project)
    await this.page.locator('#justification').fill(justification)
    await this.page.locator('#lockfile').setInputFiles({ name: file.name, mimeType: file.mimeType, buffer: Buffer.from(lockfile) })
    await expect(this.page.getByTestId('lockfile-name')).toHaveText(file.name)
    await this.page.getByRole('button', { name: 'Send for review' }).click()
  }

  item(project: string) {
    return this.list.getByRole('link').filter({ hasText: project })
  }
}
