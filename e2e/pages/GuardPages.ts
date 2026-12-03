import type { Page } from '@playwright/test'

/** What a person sees at a page their role doesn't open. */
export class DeniedPage {
  constructor(private readonly page: Page) {}

  get panel() {
    return this.page.getByTestId('denied')
  }
  get path() {
    return this.page.getByTestId('denied-path')
  }
  get yourRoles() {
    return this.page.getByTestId('your-roles')
  }
}

/** A screen that is guarded by its role already but arrives in a later sprint. */
export class ComingSoonPage {
  constructor(private readonly page: Page) {}

  get panel() {
    return this.page.getByTestId('coming-soon')
  }
}
