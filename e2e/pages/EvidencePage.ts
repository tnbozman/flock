import { expect, type Page } from '@playwright/test'

/** Evidence: the risk profile and each day's governance checks, sealed and signed once the day is over. */
export class EvidencePage {
  constructor(private readonly page: Page) {}

  get profile() {
    return this.page.getByTestId('risk-profile')
  }
  get daySummary() {
    return this.page.getByTestId('day-summary')
  }

  check(id: string) {
    return this.page.locator(`[data-test=check][data-id="${id}"]`)
  }

  async goto() {
    await this.page.goto('/evidence')
    await expect(this.page.getByRole('heading', { name: 'Evidence', level: 1 })).toBeVisible()
    await expect(this.daySummary).toBeVisible()
  }

  /** Approves the review policy in force as the risk profile, if it isn't already. */
  async approveRiskProfile() {
    const approve = this.profile.getByRole('button', { name: 'Approve the policy in force as the risk profile' })
    if (await approve.isVisible()) await approve.click()
    await expect(approve).toHaveCount(0)
  }

  /** Shows one application's or portfolio's checks. */
  async scopeTo(label: string) {
    await this.page.getByRole('combobox', { name: 'For' }).click()
    await this.page.getByRole('option', { name: label }).click()
  }
}
