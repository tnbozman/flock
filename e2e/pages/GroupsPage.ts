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
}
