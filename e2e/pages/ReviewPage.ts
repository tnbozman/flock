import { expect, type Page } from '@playwright/test'

/** The review queue: pick a request, then approve the whole tree or reject it with a way forward. */
export class ReviewPage {
  constructor(private readonly page: Page) {}

  get queue() {
    return this.page.getByTestId('queue')
  }
  get approveButton() {
    return this.page.getByTestId('approve')
  }
  get rejectButton() {
    return this.page.getByTestId('reject')
  }
  get decided() {
    return this.page.getByTestId('decided')
  }
  get problem() {
    return this.page.getByTestId('problem')
  }
  get needsAssessment() {
    return this.page.locator('section[aria-labelledby=decide-heading]').getByTestId('needs-assessment')
  }

  /** Notes on the selected request, from agents (labelled) and people. A note never decides. */
  get notes() {
    return this.page.getByTestId('notes').getByTestId('note')
  }

  async goto() {
    await this.page.goto('/review')
    await expect(this.page.getByRole('heading', { name: 'Review', level: 1 })).toBeVisible()
  }

  /** The queue entry for a project. Other tests' requests share the queue, so always pick by project. */
  entry(project: string) {
    return this.queue.getByTestId('queue-item').filter({ hasText: project })
  }

  async select(project: string) {
    await this.entry(project).click()
    await expect(this.entry(project)).toHaveAttribute('aria-current', 'true')
    await expect(this.page.getByRole('heading', { name: project, level: 2 })).toBeVisible()
  }

  async approve(project: string, reason?: string) {
    await this.select(project)
    if (reason) await this.page.locator('#decision-reason').fill(reason)
    await this.approveButton.click()
    await expect(this.decided).toContainText(`${project}: approved`)
  }

  async reject(project: string, reason: string, alternative?: string) {
    await this.select(project)
    await this.page.locator('#decision-reason').fill(reason)
    if (alternative) await this.page.locator('#decision-alternative').fill(alternative)
    await this.rejectButton.click()
    await expect(this.decided).toContainText(`${project}: rejected`)
  }
}
