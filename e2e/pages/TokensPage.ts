import { expect, type Page } from '@playwright/test'

/** Personal access tokens for npm: made here, shown once, revoked here. */
export class TokensPage {
  constructor(private readonly page: Page) {}

  get created() {
    return this.page.getByTestId('created')
  }
  get token() {
    return this.page.getByTestId('token')
  }

  async goto() {
    await this.page.goto('/tokens')
    await expect(this.page.getByRole('heading', { name: 'Access tokens', level: 1 })).toBeVisible()
  }

  /** Makes a token and returns its value, read off the page as the person would copy it. */
  async create(name: string): Promise<string> {
    await this.page.locator('#token-name').fill(name)
    await this.page.getByRole('button', { name: 'Create token' }).click()
    await expect(this.created).toBeVisible()
    return (await this.token.textContent())!.trim()
  }

  /** Makes a token for an agent with these extra scopes (read is always included) and returns its value. */
  async createForAgent(name: string, scopes: ('request' | 'note')[]): Promise<string> {
    await this.page.locator('#token-name').fill(name)
    await this.page.locator('#token-agent').check()
    for (const scope of scopes) await this.page.locator(`#scope-${scope}`).check()
    await this.page.getByRole('button', { name: 'Create token' }).click()
    await expect(this.created).toBeVisible()
    await expect(this.page.getByTestId('agent-setup')).toBeVisible()
    return (await this.token.textContent())!.trim()
  }

  row(name: string) {
    return this.page.locator(`[data-test=token-row][data-name="${name}"]`)
  }

  async revoke(name: string) {
    await this.page.getByRole('button', { name: `Revoke ${name}` }).click()
    await expect(this.row(name)).toContainText('Revoked')
  }
}
