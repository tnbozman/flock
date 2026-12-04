// flock's MCP load test (sprint 15): many agents asking check_package at once, as an assistant in every
// developer's editor does. Each call is a stateless MCP tools/call over streamable HTTP, answered from the
// database through the same mediator contract the status API uses. See docs/load-testing.md.
//
//   eval "$(tests/load/seed.sh)" && export FLOCK_URL TOKEN PACKAGE VERSION
//   k6 run tests/load/mcp.js
//
// TOKEN can be any token that reads flock: a personal token, or an agent token (read is always granted).
import http from 'k6/http'
import { check } from 'k6'

const base = __ENV.FLOCK_URL || 'http://localhost:8080'
const duration = __ENV.DURATION || '2m'
const rate = Number(__ENV.RATE || 20)
const headers = {
  Authorization: `Bearer ${__ENV.TOKEN}`,
  'Content-Type': 'application/json',
  // Streamable HTTP: the client must accept both; a stateless server answers with one JSON or SSE message.
  Accept: 'application/json, text/event-stream',
}

export const options = {
  scenarios: {
    check_package: { executor: 'constant-arrival-rate', exec: 'checkPackage', rate, timeUnit: '1s', duration, preAllocatedVUs: 10, maxVUs: 100 },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    checks: ['rate>0.99'],
    'http_req_duration{scenario:check_package}': ['p(95)<300'],
  },
}

let id = 0

/** The JSON-RPC message in an answer, whether the server sent plain JSON or one server-sent event. */
function message(res) {
  const body = String(res.body || '')
  const data = body.trimStart().startsWith('{') ? body : body.split('\n').filter((l) => l.startsWith('data:')).map((l) => l.slice(5)).join('')
  try {
    return JSON.parse(data)
  } catch {
    return null
  }
}

export function checkPackage() {
  id += 1
  const call = { jsonrpc: '2.0', id, method: 'tools/call', params: { name: 'check_package', arguments: { purl: `pkg:npm/${__ENV.PACKAGE}@${__ENV.VERSION}` } } }
  const res = http.post(`${base}/mcp`, JSON.stringify(call), { headers })
  const answer = message(res)
  check(res, {
    'the MCP call answers': (r) => r.status === 200 && answer !== null && !answer.error,
    'check_package says Approved': () => {
      const text = answer && answer.result && answer.result.content && answer.result.content[0] && answer.result.content[0].text
      return !!text && !answer.result.isError && JSON.parse(text).state === 'Approved'
    },
  })
}
