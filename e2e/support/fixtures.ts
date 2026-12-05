import { test as base, type BrowserContext, type Page } from '@playwright/test'
import type { RequestDetail } from '../../web/src/api/types'
import { AdvisoriesPage } from '../pages/AdvisoriesPage'
import { AppShell } from '../pages/AppShell'
import { AuditPage } from '../pages/AuditPage'
import { EvidencePage } from '../pages/EvidencePage'
import { ComingSoonPage, DeniedPage } from '../pages/GuardPages'
import { GroupsPage } from '../pages/GroupsPage'
import { OverviewPage } from '../pages/OverviewPage'
import { InsightsPage } from '../pages/InsightsPage'
import { NotificationsPage } from '../pages/NotificationsPage'
import { PackagesPage } from '../pages/PackagesPage'
import { RequestDetailPage } from '../pages/RequestDetailPage'
import { RequestsPage } from '../pages/RequestsPage'
import { ReviewPage } from '../pages/ReviewPage'
import { SettingsPage } from '../pages/SettingsPage'
import { SignInPage } from '../pages/SignInPage'
import { TokensPage } from '../pages/TokensPage'
import { VaultPage } from '../pages/VaultPage'
import { env } from './env'
import { FlockApi } from './flock-api'
import { people, type Person } from './people'
import { dockerfile, type Image, lockfile, type MavenRelease, mavenInventory, type PythonRelease, type Published, requirements, uniqueName, Upstream, type VersionSpec } from './upstream'

/** One signed-in person in their own browser, with a page object for every screen. */
export class Flock {
  readonly shell: AppShell
  readonly overview: OverviewPage
  readonly packages: PackagesPage
  readonly requests: RequestsPage
  readonly request: RequestDetailPage
  readonly review: ReviewPage
  readonly advisories: AdvisoriesPage
  readonly tokens: TokensPage
  readonly insights: InsightsPage
  readonly audit: AuditPage
  readonly groups: GroupsPage
  readonly evidence: EvidencePage
  readonly notifications: NotificationsPage
  readonly settings: SettingsPage
  readonly vault: VaultPage
  readonly denied: DeniedPage
  readonly comingSoon: ComingSoonPage

  constructor(
    readonly page: Page,
    readonly person: Person,
  ) {
    this.shell = new AppShell(page)
    this.overview = new OverviewPage(page)
    this.packages = new PackagesPage(page)
    this.requests = new RequestsPage(page)
    this.request = new RequestDetailPage(page)
    this.review = new ReviewPage(page)
    this.advisories = new AdvisoriesPage(page)
    this.tokens = new TokensPage(page)
    this.insights = new InsightsPage(page)
    this.audit = new AuditPage(page)
    this.groups = new GroupsPage(page)
    this.evidence = new EvidencePage(page)
    this.notifications = new NotificationsPage(page)
    this.settings = new SettingsPage(page)
    this.vault = new VaultPage(page)
    this.denied = new DeniedPage(page)
    this.comingSoon = new ComingSoonPage(page)
  }
}

/**
 * Sets the scene through the API and the upstream double, so a journey starts where it needs to
 * and spends its browser time on the steps it is about. Every name it makes is unique to the test.
 */
export class Seed {
  private readonly apis = new Map<string, Promise<FlockApi>>()

  constructor(
    private readonly request: Parameters<typeof FlockApi.as>[0],
    readonly upstream: Upstream,
  ) {}

  /** The API as a person, signed in once per test. */
  api(person: Person): Promise<FlockApi> {
    let api = this.apis.get(person.username)
    if (!api) this.apis.set(person.username, (api = FlockApi.as(this.request, person)))
    return api
  }

  /** A project name no other test uses. */
  project(label: string): string {
    return uniqueName(label)
  }

  /** Publishes a new package upstream. `trusted` puts it in the trusted scope, which makes a clean version green. */
  async version(label: string, options: VersionSpec & { trusted?: boolean } = {}): Promise<Published> {
    const name = uniqueName(label, options.trusted ? env.trustedScope : undefined)
    const [version] = await this.upstream.publish(name, options)
    return version!
  }

  /** Publishes a new Python project to the package index. */
  async python(label: string, ...versions: string[]): Promise<PythonRelease[]> {
    return this.upstream.publishPython(uniqueName(label), ...versions)
  }

  /** Publishes a new Maven artifact, in a group of its own, to the double's repository. */
  async maven(label: string, ...versions: string[]): Promise<MavenRelease[]> {
    return this.upstream.publishMaven(`org.flock.e2e.${uniqueName(label).replace(/[^a-z0-9]+/g, '')}`, label, ...versions)
  }

  mavenInventory(releases: MavenRelease[]): string {
    return mavenInventory(releases)
  }

  /** Maven versions requested by a developer and approved by a team lead: in the flock. */
  async mavenInTheFlock(releases: MavenRelease[]): Promise<RequestDetail> {
    const project = this.project('jvm')
    const pending = await (await this.api(people.developer)).submit(project, mavenInventory(releases), `Journey test: ${project} builds with these.`, 'maven')
    return (await this.api(people.teamLead)).approve(pending.summary.id)
  }

  /** Pushes a new image repository to the double's registry, one image per entry. */
  async images(label: string, ...images: { tags?: string[] }[]): Promise<Image[]> {
    return this.upstream.publishImages(`flock-e2e/${uniqueName(label)}`, ...images)
  }

  dockerfile(images: Image[]): string {
    return dockerfile(images)
  }

  /** Images requested by a developer and approved by a team lead: in the flock. */
  async imagesInTheFlock(images: Image[]): Promise<RequestDetail> {
    const project = this.project('images')
    const pending = await (await this.api(people.developer)).submit(project, dockerfile(images), `Journey test: ${project} runs these.`, 'oci')
    return (await this.api(people.teamLead)).approve(pending.summary.id)
  }

  requirements(releases: PythonRelease[]): string {
    return requirements(releases)
  }

  /** Python releases requested by a developer and approved by a team lead: in the flock. */
  async pythonInTheFlock(releases: PythonRelease[], by: Person = people.developer): Promise<RequestDetail> {
    const project = this.project('py')
    const pending = await (await this.api(by)).submit(project, requirements(releases), `Journey test: ${project} needs these.`, 'pypi')
    return (await this.api(people.teamLead)).approve(pending.summary.id)
  }

  lockfile(project: string, versions: Published[]): string {
    return lockfile(project, versions)
  }

  /** A developer's request for these versions, waiting for review. */
  async pendingRequest(project: string, versions: Published[], by: Person = people.developer, justification = `Journey test: ${project} needs these.`): Promise<RequestDetail> {
    const api = await this.api(by)
    return api.submit(project, lockfile(project, versions), justification)
  }

  /** A developer's request for these versions, turned away by a team lead. */
  async rejectedRequest(project: string, versions: Published[], reason: string): Promise<RequestDetail> {
    const pending = await this.pendingRequest(project, versions)
    return (await this.api(people.teamLead)).reject(pending.summary.id, reason)
  }

  /** Versions requested by a developer and approved by a team lead: in the flock. */
  async inTheFlock(versions: Published[]): Promise<RequestDetail> {
    const project = this.project('flock')
    const pending = await this.pendingRequest(project, versions)
    // A clean version of a package already in the flock is green and joins on its own.
    return pending.summary.status === 'Approved' ? pending : (await this.api(people.teamLead)).approve(pending.summary.id)
  }
}

interface Fixtures {
  /** Signs a person in, in a browser of their own, and returns their screens. Call it once per person in a journey. */
  signIn: (person: Person, returnTo?: string) => Promise<Flock>
  upstream: Upstream
  seed: Seed
}

export const test = base.extend<Fixtures>({
  upstream: async ({ request }, use) => {
    await use(new Upstream(request))
  },

  seed: async ({ request, upstream }, use) => {
    await use(new Seed(request, upstream))
  },

  signIn: async ({ browser, baseURL, viewport, video }, use, testInfo) => {
    const opened: { context: BrowserContext; page: Page; person: Person }[] = []
    const mode = typeof video === 'string' ? video : video.mode
    await use(async (person, returnTo) => {
      const context = await browser.newContext({
        baseURL,
        viewport,
        recordVideo: mode === 'off' ? undefined : { dir: testInfo.outputPath(`video-${person.username}`) },
      })
      const page = await context.newPage()
      opened.push({ context, page, person })
      await new SignInPage(page).signIn(person, returnTo)
      return new Flock(page, person)
    })

    const failed = testInfo.status !== testInfo.expectedStatus
    for (const { context, page, person } of opened) {
      if (failed) {
        const shot = await page.screenshot({ fullPage: true }).catch(() => null)
        if (shot) await testInfo.attach(`${person.username} at the end`, { body: shot, contentType: 'image/png' })
      }
      const recording = page.video()
      await context.close()
      if (recording && failed && mode !== 'off') {
        await testInfo.attach(`${person.username} video`, { path: await recording.path(), contentType: 'video/webm' })
      } else if (recording) {
        await recording.delete().catch(() => undefined)
      }
    }
  },
})

export { expect } from '@playwright/test'
export { people } from './people'
