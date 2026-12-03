import { expect, type Page } from '@playwright/test'

/** Settings, for admins: the review policy, what provisioning brought in, and the teams. */
export class SettingsPage {
  constructor(private readonly page: Page) {}

  get autoApproveGreen() {
    return this.page.getByRole('switch', { name: 'Green versions join on their own' })
  }
  get policyChanged() {
    return this.page.getByTestId('policy-changed')
  }
  get provisioning() {
    return this.page.getByTestId('provisioning')
  }

  async goto() {
    await this.page.goto('/settings')
    await expect(this.page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible()
    await expect(this.policyChanged).toBeVisible()
  }

  /** Turns green auto-approval on or off, and waits for flock to say it saved. */
  async setAutoApproveGreen(on: boolean) {
    if ((await this.autoApproveGreen.isChecked()) !== on) await this.autoApproveGreen.click()
    await expect(this.policyChanged).toContainText('Saved')
    await expect(this.autoApproveGreen).toBeChecked({ checked: on })
  }

  team(name: string) {
    return this.page.locator(`[data-test=team-row][data-name="${name}"]`)
  }

  /** Opens a team and returns the list of its people. */
  async openTeam(name: string) {
    await this.team(name).getByRole('button').click()
    const members = this.team(name).getByTestId('members')
    await expect(members).toBeVisible()
    return members
  }
}
