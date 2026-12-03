// flock's load test (sprint 10): package managers hammering the gate, as CI fleets do on a Monday morning.
// Every answer is a live decision against the database and a live, hash-verified fetch from upstream,
// because flock keeps no cache. See docs/load-testing.md.
//
//   eval "$(tests/load/seed.sh)" && export FLOCK_URL TOKEN PACKAGE VERSION TARBALL DENIED_TARBALL
//   k6 run tests/load/gate.js                      # the 2-minute load test
//   DURATION=2h RATE=20 k6 run tests/load/gate.js  # a soak test
import http from 'k6/http'
import encoding from 'k6/encoding'
import { check } from 'k6'

const base = __ENV.FLOCK_URL || 'http://localhost:8080'
const duration = __ENV.DURATION || '2m'
const rate = Number(__ENV.RATE || 40)
// Package managers send a personal token as the Basic password (or as a bearer token).
const auth = { Authorization: `Basic ${encoding.b64encode(`load:${__ENV.TOKEN}`)}` }

export const options = {
  scenarios: {
    metadata: { executor: 'constant-arrival-rate', exec: 'metadata', rate, timeUnit: '1s', duration, preAllocatedVUs: 20, maxVUs: 200 },
    download: { executor: 'constant-arrival-rate', exec: 'download', rate: Math.max(1, rate / 2), timeUnit: '1s', duration, preAllocatedVUs: 20, maxVUs: 200 },
    denied: { executor: 'constant-arrival-rate', exec: 'denied', rate: Math.max(1, rate / 8), timeUnit: '1s', duration, preAllocatedVUs: 5, maxVUs: 50 },
    status: { executor: 'constant-arrival-rate', exec: 'status', rate: Math.max(1, rate / 8), timeUnit: '1s', duration, preAllocatedVUs: 5, maxVUs: 50 },
  },
  thresholds: {
    // A refusal the test asked for (a denied version) is a pass; anything else that fails is not.
    'http_req_failed{expected:yes}': ['rate<0.01'],
    checks: ['rate>0.99'],
    'http_req_duration{scenario:metadata}': ['p(95)<500'],
    'http_req_duration{scenario:download}': ['p(95)<1000'],
    'http_req_duration{scenario:status}': ['p(95)<300'],
    'http_req_duration{scenario:denied}': ['p(95)<300'],
  },
}

export function metadata() {
  const res = http.get(`${base}/npm/${__ENV.PACKAGE}`, { headers: auth, tags: { expected: 'yes' } })
  check(res, {
    'metadata is served': (r) => r.status === 200,
    'only the approved version is listed': (r) => r.status === 200 && r.json('versions') && Object.keys(r.json('versions')).join() === __ENV.VERSION,
  })
}

export function download() {
  const res = http.get(`${base}${__ENV.TARBALL}`, { headers: auth, tags: { expected: 'yes' }, responseType: 'binary' })
  check(res, { 'the approved tarball downloads': (r) => r.status === 200 && r.body.byteLength > 0 })
}

export function denied() {
  // Not approved: the gate must refuse it every time, under load as when idle (it fails closed).
  const res = http.get(`${base}${__ENV.DENIED_TARBALL}`, { headers: auth, tags: { expected: 'no' }, responseCallback: http.expectedStatuses(403, 404) })
  check(res, { 'an unapproved version is refused': (r) => r.status === 403 || r.status === 404 })
}

export function status() {
  const purl = encodeURIComponent(`pkg:npm/${__ENV.PACKAGE}@${__ENV.VERSION}`)
  const res = http.get(`${base}/api/v1/status?purl=${purl}`, { headers: { Authorization: `Bearer ${__ENV.TOKEN}` }, tags: { expected: 'yes' } })
  check(res, { 'status answers Approved': (r) => r.status === 200 && r.json('state') === 'Approved' })
}
