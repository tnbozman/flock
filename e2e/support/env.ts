/** Where the stack under test lives. CI and `docker compose -f compose.yaml -f compose.e2e.yaml up` use these defaults. */
export const env = {
  /** The flock host, serving the web app and the API. */
  flock: process.env.FLOCK_URL ?? 'http://localhost:8080',
  /** Keycloak, with the realm in deploy/keycloak. */
  keycloak: process.env.KEYCLOAK_URL ?? 'http://localhost:8081',
  /** The upstream double's control API, as the test runner reaches it. */
  upstream: process.env.UPSTREAM_URL ?? 'http://localhost:4873',
  /** Packages in this scope take the trusted-scope lane (Intake:TrustedScopes in compose.e2e.yaml). */
  trustedScope: process.env.TRUSTED_SCOPE ?? '@flock-e2e-trusted',
}
