import { SignInPage } from '../pages/SignInPage'
import { everyRole } from '../support/people'
import { expect, people, test } from '../support/fixtures'

// Sprint 1's promise, in a browser: everyone signs in through Keycloak, and each role sees its own flock.
test.describe('signing in', () => {
  for (const person of everyRole) {
    test(`${person.role ?? 'someone with no role'} (${person.username}) signs in and sees their own navigation`, async ({ signIn }) => {
      const { shell, overview } = await signIn(person)

      await expect(overview.greeting).toHaveText(`Good to see you, ${person.displayName.split(' ')[0]}`)
      expect(await shell.navLabels()).toEqual(person.nav)
      if (person.role) {
        await expect(overview.roles).toHaveText(person.role)
        await expect(overview.noRole).toBeHidden()
      } else {
        await expect(overview.noRole).toContainText("you don't have a flock role yet")
        await expect(shell.nav).toContainText('Nothing here until you have a flock role')
      }
    })
  }

  test('a link followed while signed out lands on its page after sign-in', async ({ page }) => {
    await page.goto('/packages?q=left')
    await expect(page).toHaveURL(/\/signin\?returnTo=/)

    await new SignInPage(page).withKeycloak(people.reader)

    await expect(page).toHaveURL(/\/packages\?q=left$/)
    await expect(page.getByRole('heading', { name: 'Packages', level: 1 })).toBeVisible()
  })

  test('signing out ends the session in flock and at Keycloak', async ({ signIn }) => {
    const { page, shell } = await signIn(people.developer)

    await shell.signOut()
    await page.goto('/tokens')

    await expect(page).toHaveURL(/\/signin\?returnTo=(%2F|\/)tokens$/)

    // Keycloak's session ended too: signing in again asks for the password.
    await new SignInPage(page).keycloakButton.click()
    await expect(page.locator('#password')).toBeVisible()
  })
})
