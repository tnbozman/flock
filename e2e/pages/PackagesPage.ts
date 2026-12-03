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

  /** Opens a quarantined version's fix path: how it gets out of the sick pen. */
  async openFixPath(purl: string) {
    await this.row(purl).getByRole('button', { name: 'How to get it out' }).click()
    await expect(this.fixPath(purl).getByTestId('fix-summary')).toBeVisible()
  }

  fixPath(purl: string) {
    return this.row(purl).getByTestId('fix-path')
  }
}
