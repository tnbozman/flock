import { expect, type Page } from '@playwright/test'

/** Groups: the applications and portfolios that Requests, Insights and evidence report by. */
export class GroupsPage {
  constructor(private readonly page: Page) {}

  get list() {
    return this.page.getByTestId('groups')
  }

  row(key: string) {
    return this.page.locator(`[data-test=group-row][data-key="${key}"]`)
  }

  async goto() {
    await this.page.goto('/groups')
    await expect(this.page.getByRole('heading', { name: 'Groups', level: 1 })).toBeVisible()
  }

  /** Registers an application under the key the GRC platform knows it by, with the projects it ships. */
  async createApplication(key: string, name: string, projects: string[], criticality: 'Low' | 'Medium' | 'High' | 'Critical' = 'High') {
    await this.page.getByRole('button', { name: 'New group' }).click()
    const form = this.page.getByRole('region', { name: 'New group' })
    await form.getByLabel('Key').fill(key)
    await form.getByLabel('Name').fill(name)
    await form.getByRole('combobox', { name: 'Criticality' }).click()
    await this.page.getByRole('option', { name: criticality, exact: true }).click()
    await form.getByText('Internet-facing', { exact: true }).click()
    await form.getByLabel('Projects').fill(projects.join('\n'))
    await form.getByRole('button', { name: 'Create group' }).click()
    await expect(this.row(key)).toBeVisible()
  }

  /** Opens a group's details by clicking its row, unless they are open already (as after creating it). */
  async open(key: string) {
    const toggle = this.row(key).getByRole('button').first()
    if ((await toggle.getAttribute('aria-expanded')) !== 'true') await toggle.click()
    await expect(this.status(key)).toBeVisible()
  }

  /** An application's patching status panel. */
  status(key: string) {
    return this.row(key).getByRole('region', { name: 'Patching status' })
  }

  /** One known vulnerability in what an application ships, by component. */
  finding(key: string, component: string) {
    return this.status(key).getByTestId('finding').filter({ hasText: component })
  }

  check(key: string, id: string) {
    return this.status(key).locator(`[data-test=app-check][data-id="${id}"]`)
  }

  /** Records a release by hand, as CI would with flock sbom push, from a CycloneDX SBOM. */
  async recordRelease(key: string, version: string, sbom: object) {
    const status = this.status(key)
    await status.getByLabel('CycloneDX SBOM (JSON)').setInputFiles({ name: 'bom.json', mimeType: 'application/json', buffer: Buffer.from(JSON.stringify(sbom)) })
    await status.getByLabel('Version').fill(version)
    await status.getByRole('button', { name: 'Record a release' }).click()
    await expect(status.getByTestId('release').filter({ hasText: version })).toBeVisible()
  }
}
