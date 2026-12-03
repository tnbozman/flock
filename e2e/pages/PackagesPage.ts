import { expect, type Page } from '@playwright/test'

/** The fold: every version flock has decided on. */
export class PackagesPage {
  constructor(private readonly page: Page) {}

  async goto() {
    await this.page.goto('/packages')
    await expect(this.page.getByRole('heading', { name: 'Packages', level: 1 })).toBeVisible()
  }

  async search(text: string) {
    await this.page.locator('#package-search').fill(text)
    await this.page.getByRole('button', { name: 'Search' }).click()
  }

  row(purl: string) {
    return this.page.locator(`[data-test=version-row][data-purl="${purl}"]`)
  }
}
