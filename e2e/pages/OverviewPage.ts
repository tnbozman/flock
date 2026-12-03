import { expect, type Page } from '@playwright/test'

/** The overview: a greeting, the person's roles, and "Is it in the flock?". */
export class OverviewPage {
  constructor(private readonly page: Page) {}

  get greeting() {
    return this.page.getByTestId('greeting')
  }
  get roles() {
    return this.page.getByTestId('roles')
  }
  get noRole() {
    return this.page.getByTestId('no-role')
  }
  get result() {
    return this.page.getByTestId('result')
  }
  get state() {
    return this.page.getByTestId('state')
  }
  get alternatives() {
    return this.page.getByTestId('alternatives')
  }
  get decision() {
    return this.page.getByTestId('decision')
  }

  async goto() {
    await this.page.goto('/')
    await expect(this.greeting).toBeVisible()
  }

  /** Asks whether a version is in the flock and waits for the answer. */
  async check(purl: string) {
    await this.page.locator('#purl').fill(purl)
    await this.page.getByRole('button', { name: 'Check' }).click()
    await expect(this.result).toContainText(purl)
  }
}
