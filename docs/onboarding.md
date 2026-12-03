# Bringing an organisation onto flock

This guide takes an organisation from "everyone installs from the public registries" to "every
package comes through flock, and nothing gets round it". It borrows the rollout that
[JFrog Curation](https://jfrog.com/help/r/jfrog-security-user-guide/products/curation) and
[Sonatype Repository Firewall](https://help.sonatype.com/en/firewall-quickstart.html) recommend for
their own gates: **watch first, then pilot, then block**, and measure each step before the next.

flock differs from both in one way that shapes the rollout: it keeps no cache and has no
pass-through mode. A gate that lets unapproved packages through "just for now" is a gate people
learn to rely on being open, so flock always fails closed. Instead, the watch phase happens *beside*
the gate: teams keep installing from the public registries while their existing dependencies are
brought into the flock, and nobody is switched over until what they already use is approved.

| Phase | How long | Clients point at | What flock blocks | Leave when |
| --- | --- | --- | --- | --- |
| 0. Stand up | 1 week | the public registries | nothing yet | sign-in, teams and notifications work |
| 1. Watch | 2 to 4 weeks | the public registries | nothing yet | the pilot's lockfiles are approved and the review queue is calm |
| 2. Pilot | 2 to 4 weeks | flock, for one or two teams | the pilot teams' strays | the pilot has a week with no bypass requests |
| 3. Roll out | team by team | flock | everyone's strays | every team is on flock |
| 4. Lock down | from the first team on | flock, and nothing else reachable | everything that tries to go round | [egress-lockdown.md](egress-lockdown.md) is in place |

## Phase 0: stand flock up

1. Install it with the Helm chart ([operations.md](operations.md)), with two or more replicas, the
   shared Trivy server, and OpenTelemetry going to your monitoring.
2. Connect sign-in ([identity.md](identity.md)) and map your groups to flock's roles: developers ask,
   team leads decide, cyber leads assess risk and read the audit trail, admins run flock.
3. Turn on provisioning over SCIM ([provisioning.md](provisioning.md)) so teams in flock follow your
   directory, and requests go to the right team's leads.
4. Send notifications where people already look ([notifications.md](notifications.md)): a chat
   channel for team leads, and CloudEvents to your SIEM.
5. Decide your review policy. The default auto-approves green trees (nothing of concern found) and
   sends anything amber or red to a team lead, with red waiting for a cyber lead's assessment first
   ([advisories.md](advisories.md)). Start there.

## Phase 1: watch

This is the phase the commercial gates call "audit mode": learn what you have, and what the policy
would do with it, without breaking a single build.

1. **Bring in what you already use.** Each team sends its current lockfiles (`package-lock.json`,
   a hashed `requirements.txt`, `packages.lock.json`, a Maven build's downloads) from **Requests**, or
   from CI with the API (below). Green trees join on their own. The rest is the real work of this
   phase: team leads approve or reject, and cyber leads assess the red.
2. **Watch the dashboard** ([insights.md](insights.md)). It shows how many requests were made and
   decided, the median wait for a human decision, the tiers, the signals that sent trees to review,
   and quarantines and lost sheep. A long wait or a big amber pile is the thing to fix before any
   team is switched over.
3. **Tune the policy with replay.** Before changing a rule, an admin replays it against up to 90 days
   of real requests: flock says how many it would have auto-approved, how many hours of waiting that
   saves, and, most importantly, which trees a team lead turned away that the rule would have let in.
   Only change the policy when that list is empty or you accept it. Every change is in the audit trail.
4. **Agree the escape hatch.** Write down how a developer gets an urgent package (ask in flock and
   page the team's lead), and how long a decision should take. The dashboard's median wait is the
   number to hold yourselves to.

## Phase 2: pilot

Pick one or two teams with active projects and a lead who will give feedback.

1. Switch their machines and CI to flock (client config below). Every install now goes through the
   gate: approved versions are served, verified against their recorded hashes, and everything else
   is absent from the index, so resolvers pick an approved version or fail with a reason.
2. Watch for the questions people ask. Most are "my new dependency isn't there", answered by asking
   for it; a few will show a policy that is too strict or too slow.
3. Leave when the pilot has gone a week without anyone asking to be let round the gate.

## Phase 3: roll out

Move the remaining teams over, a few at a time, each after its lockfiles are in the flock. Start
the egress lockdown with the first team (phase 4), not after the last: a gate with an open fence
beside it only stops people who weren't going to stray.

## Phase 4: lock down

Make flock the only way out. [egress-lockdown.md](egress-lockdown.md) covers the firewall, laptops,
CI runners and the routes people find round a gate.

## Client configuration

Every package manager authenticates with a flock token: a personal token for people (made under
**Access tokens**) and a team token for CI. Replace `flock.example.com` with your address.

**npm, pnpm and yarn** ([npm.md](npm.md)), in `.npmrc` (user or project):

```sh
npm config set registry https://flock.example.com/npm/
npm config set //flock.example.com/npm/:_authToken "$FLOCK_TOKEN"
```

Commit a project `.npmrc` with `registry=https://flock.example.com/npm/` (no token), so nobody
installs from the public registry by accident, and let each machine add the token.

**pip and uv** ([pypi.md](pypi.md)), with the token as the password:

```sh
pip config set global.index-url "https://__token__:$FLOCK_TOKEN@flock.example.com/pypi/simple/"
# or, without the token in a file: PIP_INDEX_URL / UV_INDEX_URL in the environment, or ~/.netrc
```

**NuGet** ([nuget.md](nuget.md)), in `nuget.config`, clearing the default source:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="flock" value="https://flock.example.com/nuget/v3/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <flock>
      <add key="Username" value="me" />
      <add key="ClearTextPassword" value="%FLOCK_TOKEN%" />
    </flock>
  </packageSourceCredentials>
</configuration>
```

**Maven and Gradle** ([maven.md](maven.md)): flock as the mirror of every repository
(`<mirrorOf>*</mirrorOf>` in `settings.xml`), or as the only repository in Gradle's
`dependencyResolutionManagement` and `pluginManagement`, with the token as the password.

**Container images** ([oci.md](oci.md)):

```sh
echo "$FLOCK_TOKEN" | docker login flock.example.com --username me --password-stdin
docker pull flock.example.com/oci/docker.io/library/nginx@sha256:<digest>
```

and in Kubernetes, an image pull secret plus the sample Kyverno policy that admits only images from
flock, pinned by digest.

Roll these out with the tools you already use for developer machines (MDM, a dotfiles repo, a
devcontainer base image) rather than asking each developer to type them.

## CI

1. **Make a team token** for each team's pipelines (**Access tokens**, or
   `POST /api/v1/teams/{id}/tokens`). It lasts up to 90 days, so store it in the CI system's secrets
   and set a reminder to rotate it.
2. **Configure the clients** as above, from that secret, in a shared pipeline template, so every
   pipeline gets it.
3. **Fail the build when a lockfile points round flock.** A lockfile records where each package came
   from. Check that every resolved address is flock's, and that integrity hashes are present:

   ```sh
   # npm: every resolved tarball must come through flock
   if jq -r '.packages[]?.resolved // empty' package-lock.json | grep -v '^https://flock.example.com/npm/' ; then
     echo "package-lock.json resolves packages outside flock" >&2; exit 1
   fi
   # pip: hashes are required, and only flock's index
   pip install --require-hashes --index-url "https://__token__:$FLOCK_TOKEN@flock.example.com/pypi/simple/" -r requirements.txt
   # NuGet: locked mode, so restore can't quietly change versions
   dotnet restore --locked-mode
   ```

4. **Ask for new dependencies from CI**, if you like: a pipeline on a dependency-update branch can
   send its lockfile to `POST /api/v1/requests` with a developer's token, so the request is waiting
   for a lead before anyone opens the pull request. A team token reads the flock; it doesn't ask.
5. **Check a version before you ship it** with `GET /api/v1/status?purl=pkg:npm/left-pad@1.3.0`,
   which answers whether it is approved, quarantined, gone upstream or rejected.
6. **Lock down the runners' egress** too ([egress-lockdown.md](egress-lockdown.md#ci-runners)).

## Measuring the rollout

Track these on the Insights dashboard and in Grafana ([operations.md](operations.md#monitoring)),
and review them with each phase:

- **Median wait for a human decision.** If it climbs, people will look for ways round the gate.
- **Share of approvals made by policy.** Rising is good, as long as replay shows the policy isn't
  letting in what people turn away.
- **Refusals at the gate** (`flock.gateway.decisions` with an outcome other than `served`, such as `gateway.not-approved`): high at first, then
  falling as teams ask before they install.
- **Quarantines and lost sheep.** The reason you're doing this. Each one is a version flock took out
  of your supply chain before, or as soon as, it went bad.
