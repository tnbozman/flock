import { expect, type Page } from '@playwright/test'

/** Keys and vaults, for super admins: the provisioning tokens SCIM clients use. */
export class VaultPage {
  constructor(private readonly page: Page) {}

  get created() {
    return this.page.getByTestId('created')
  }
  get endpoint() {
    return this.page.getByTestId('endpoint')
  }

  async goto() {
    await this.page.goto('/vault')
    await expect(this.page.getByRole('heading', { name: 'Keys and vaults', level: 1 })).toBeVisible()
  }

  /** Makes a provisioning token and returns its value, read off the page as the person would copy it. */
  async create(name: string): Promise<string> {
    await this.page.locator('#provisioning-name').fill(name)
    await this.page.getByRole('button', { name: 'Create provisioning token' }).click()
    await expect(this.created).toBeVisible()
    return (await this.page.getByTestId('token').textContent())!.trim()
  }

  row(name: string) {
    return this.page.locator(`[data-test=token-row][data-name="${name}"]`)
  }

  async revoke(name: string) {
    await this.page.getByRole('button', { name: `Revoke ${name}` }).click()
    await expect(this.row(name)).toContainText('Revoked')
  }
}
