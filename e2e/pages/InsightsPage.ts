import { expect, type Page } from '@playwright/test'

/** Insights: the dashboard everyone sees, and the rule replay admins use before changing the review policy. */
export class InsightsPage {
  constructor(private readonly page: Page) {}

  get highlights() {
    return this.page.getByTestId('highlights')
  }
  get submitted() {
    return this.page.getByTestId('tile-submitted')
  }
  /** The number on the submitted tile. */
  get submittedCount() {
    return this.submitted.locator('dd').first()
  }
  get replayPanel() {
    return this.page.getByRole('region', { name: 'Try a rule before you turn it on' })
  }
  get verdict() {
    return this.page.getByTestId('verdict')
  }
  get wouldHaveLetIn() {
    return this.page.getByTestId('let-in')
  }

  async goto() {
    await this.page.goto('/insights')
    await expect(this.page.getByRole('heading', { name: 'Insights', level: 1 })).toBeVisible()
    await expect(this.highlights).toBeVisible()
  }

  /** Replays a rule auto-approving trees whose versions are all in these tiers. */
  async replay(tiers: ('green' | 'amber' | 'red')[]) {
    for (const tier of ['green', 'amber', 'red'] as const) {
      const box = this.replayPanel.getByRole('checkbox', { name: tier, exact: true })
      if ((await box.isChecked()) !== tiers.includes(tier)) await box.click()
    }
    await this.replayPanel.getByRole('button', { name: 'Replay against history' }).click()
    await expect(this.verdict).toBeVisible()
  }

  /** Narrows the dashboard to one application or portfolio. */
  async scopeTo(label: string) {
    await this.page.getByRole('combobox', { name: 'For' }).click()
    await this.page.getByRole('option', { name: label }).click()
  }
}
