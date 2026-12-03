import { env } from './env'

/** Waits for the stack: flock ready (database migrated), Keycloak's realm served, the upstream double up. */
export default async function globalSetup() {
  const deadline = Date.now() + 180_000
  const targets = [`${env.flock}/health/ready`, `${env.keycloak}/realms/flock/.well-known/openid-configuration`, `${env.upstream}/health`]
  for (const url of targets) {
    for (;;) {
      try {
        if ((await fetch(url)).ok) break
      } catch {
        // not up yet
      }
      if (Date.now() > deadline) throw new Error(`The stack isn't up: ${url} didn't answer within 3 minutes.`)
      await new Promise((resolve) => setTimeout(resolve, 2000))
    }
  }
}
