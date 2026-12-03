import { expect, type Page } from '@playwright/test'
import type { Person } from '../support/people'

/** flock's sign-in page and the Keycloak login form it hands over to. */
export class SignInPage {
  constructor(private readonly page: Page) {}

  get keycloakButton() {
    return this.page.locator('[data-provider=keycloak]')
  }

  async goto(returnTo?: string) {
    await this.page.goto(returnTo ? `/signin?returnTo=${encodeURIComponent(returnTo)}` : '/signin')
  }

  /** Starts sign-in with Keycloak and fills its form. Lands wherever flock was taking the person. */
  async withKeycloak(person: Person) {
    await this.keycloakButton.click()
    // Keycloak's own login page (realm theme): plain ids, stable across versions.
    await this.page.locator('#username').fill(person.username)
    await this.page.locator('#password').fill(person.username)
    await this.page.locator('#kc-login').click()
    await this.page.waitForURL((url) => !url.pathname.startsWith('/auth/callback') && !url.pathname.startsWith('/realms/'))
  }

  /** The whole sign-in, from flock's front door, ending on the app shell. */
  async signIn(person: Person, returnTo?: string) {
    await this.goto(returnTo)
    await this.withKeycloak(person)
    await expect(this.page.getByTestId('user-name')).toHaveText(person.displayName)
  }
}
