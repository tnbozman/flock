import type { FlockRole } from '../../web/src/api/types'

/** A test person from the development realm (deploy/keycloak/flock-realm.json). Each password is the username. */
export interface Person {
  username: string
  displayName: string
  role: FlockRole | null
  /** The navigation they should see, in order. */
  nav: string[]
}

const read = ['Overview', 'Packages']
const tail = ['Advisories', 'Insights', 'Groups', 'Access tokens']
/** Cyber leads and admins also read the evidence and the audit trail. */
const audited = ['Advisories', 'Insights', 'Groups', 'Evidence', 'Audit trail', 'Access tokens']

/** One person per role, named for what they do. */
export const people = {
  superAdmin: {
    username: 'keeper',
    displayName: 'Kai Keeper',
    role: 'flock.super-admin',
    nav: [...read, ...audited, 'Settings', 'Keys and vaults'],
  },
  admin: { username: 'admin', displayName: 'Ari Admin', role: 'flock.admin', nav: [...read, ...audited, 'Settings'] },
  teamLead: { username: 'lead', displayName: 'Lee Lead', role: 'flock.team-lead', nav: [...read, 'Requests', 'Review', ...tail] },
  cyberLead: { username: 'cyber', displayName: 'Cy Cyberlead', role: 'flock.cyber-lead', nav: [...read, ...audited] },
  developer: { username: 'dev', displayName: 'Dana Developer', role: 'flock.developer', nav: [...read, 'Requests', ...tail] },
  reader: { username: 'reader', displayName: 'Rae Reader', role: 'flock.reader', nav: [...read, ...tail] },
  newcomer: { username: 'newcomer', displayName: 'Nia Newcomer', role: null, nav: [] },
} satisfies Record<string, Person>

export const everyRole: Person[] = Object.values(people)
