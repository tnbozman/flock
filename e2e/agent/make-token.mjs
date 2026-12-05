// Makes the flock agent's token for the journey stack (compose.e2e.yaml), as a person would in flock: Dana Developer
// signs in (the development realm's password grant) and makes an agent token with the note scope. It is written
// where the agent reads it (Agent__Flock__TokenFile), which the agent re-reads on every run.
// Plain Node, no dependencies.
import { writeFile } from 'node:fs/promises'

const flock = process.env.FLOCK_URL ?? 'http://flock:8080'
const keycloak = process.env.KEYCLOAK_URL ?? 'http://keycloak:8080'
const out = process.env.TOKEN_FILE ?? '/run/flock-agent/token'

async function waitFor(url) {
  const deadline = Date.now() + 300_000
  for (;;) {
    try {
      if ((await fetch(url)).ok) return
    } catch {
      // not up yet
    }
    if (Date.now() > deadline) throw new Error(`${url} didn't answer within 5 minutes`)
    await new Promise((resolve) => setTimeout(resolve, 2000))
  }
}

await waitFor(`${flock}/health/ready`)
await waitFor(`${keycloak}/realms/flock/.well-known/openid-configuration`)

const signIn = await fetch(`${keycloak}/realms/flock/protocol/openid-connect/token`, {
  method: 'POST',
  body: new URLSearchParams({ grant_type: 'password', client_id: 'flock-web', scope: 'openid', username: 'dev', password: 'dev' }),
})
if (!signIn.ok) throw new Error(`Keycloak refused dev: ${signIn.status} ${await signIn.text()}`)
const { access_token: person } = await signIn.json()

const made = await fetch(`${flock}/api/v1/tokens`, {
  method: 'POST',
  headers: { Authorization: `Bearer ${person}`, 'Content-Type': 'application/json' },
  body: JSON.stringify({ name: 'flock-agent', days: 30, agent: true, scopes: ['note'] }),
})
if (made.status !== 201) throw new Error(`flock refused the agent token: ${made.status} ${await made.text()}`)
const { token } = await made.json()
await writeFile(out, token, { mode: 0o644 })
console.log(`The flock agent's token is in ${out}.`)
