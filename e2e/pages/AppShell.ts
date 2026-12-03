import { expect, type Page } from '@playwright/test'

/** The frame around every signed-in page: navigation, who is signed in, sign out. */
export class AppShell {
  constructor(private readonly page: Page) {}

  get nav() {
    return this.page.getByTestId('nav').first()
  }
  get userName() {
    return this.page.getByTestId('user-name')
  }
  /** The bell in the header, which leads to the notifications. */
  get bell() {
    return this.page.getByTestId('notifications-bell')
  }
  get unreadCount() {
    return this.page.getByTestId('unread-count')
  }

  get signOutButton() {
    return this.page.getByTestId('sign-out')
  }

  /** The labels in the main navigation, in order. */
  async navLabels(): Promise<string[]> {
    return this.nav.getByTestId('nav-label').allTextContents()
  }

  navItem(label: string) {
    return this.nav.locator(`[data-test=nav-item][data-nav="${label}"]`)
  }

  async open(label: string) {
    await this.navItem(label).click()
  }

  async signOut() {
    await this.signOutButton.click()
    await expect(this.page).toHaveURL(/\/signin/)
  }
}
