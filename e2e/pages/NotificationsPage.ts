import { expect, type Page } from '@playwright/test'

/** Notifications: what happened to the flock that this person should know about. */
export class NotificationsPage {
  constructor(private readonly page: Page) {}

  get list() {
    return this.page.getByTestId('notifications')
  }

  async goto() {
    await this.page.goto('/notifications')
    await expect(this.page.getByRole('heading', { name: 'Notifications', level: 1 })).toBeVisible()
  }

  /** The notification whose title mentions this text, such as a unique package name. */
  about(text: string) {
    return this.page.getByTestId('notification').filter({ has: this.page.getByTestId('notification-title').filter({ hasText: text }) })
  }

  /** Opens a notification: marks it read and follows its link. */
  async open(text: string) {
    await this.about(text).getByTestId('open').click()
  }
}
