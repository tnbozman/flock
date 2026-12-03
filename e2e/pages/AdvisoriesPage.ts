import { expect, type Page } from '@playwright/test'

/** The sick pen: check a version's advisories, accept a risk (cyber leads), scan the flock. */
export class AdvisoriesPage {
  constructor(private readonly page: Page) {}

  get checked() {
    return this.page.getByTestId('checked')
  }
  get assessForm() {
    return this.page.getByTestId('assess-form')
  }
  get recorded() {
    return this.page.getByTestId('recorded')
  }
  get scanButton() {
    return this.page.getByTestId('scan')
  }
  get scanResult() {
    return this.page.getByTestId('scan-result')
  }
  get watchStatus() {
    return this.page.getByTestId('watch-status')
  }
  get headCount() {
    return this.page.getByTestId('head-count')
  }
  get countButton() {
    return this.page.getByTestId('count')
  }

  /** Counts the flock now (cyber leads and admins), and waits for the result. */
  async countTheFlock() {
    const counted = this.page.waitForResponse((r) => r.url().endsWith('/api/v1/head-count') && r.request().method() === 'POST')
    await this.countButton.click()
    expect((await counted).status()).toBe(200)
  }

  get pen() {
    return this.page.getByTestId('pen')
  }

  async goto(purl?: string) {
    await this.page.goto(purl ? `/advisories?purl=${encodeURIComponent(purl)}` : '/advisories')
    await expect(this.page.getByRole('heading', { name: 'Advisories', level: 1 })).toBeVisible()
  }

  async check(purl: string) {
    await this.page.getByTestId('purl').fill(purl)
    await this.page.getByTestId('check').click()
    await expect(this.checked).toBeVisible()
  }

  advisory(id: string) {
    return this.page.getByTestId(`advisory-${id}`)
  }

  /** Records a risk assessment for the advisories already ticked (the severe ones, by default). */
  async acceptRisk(rationale: string) {
    await this.page.getByTestId('rationale').fill(rationale)
    await this.page.getByTestId('assess').click()
    await expect(this.recorded).toBeVisible()
  }

  async scan() {
    await this.scanButton.click()
    await expect(this.scanResult).toBeVisible()
  }

  penned(purl: string) {
    return this.page.locator(`[data-test=pen-item][data-purl="${purl}"]`)
  }
}
