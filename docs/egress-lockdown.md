# Making flock the only way in

flock decides which packages your organisation may install. That only means something if nothing
else can reach the public registries. This guide closes the field: the network lets **only flock**
talk to package registries, and every other machine (laptops, build agents, servers, clusters) has
to come through it.

The principle is simple: **block by destination at the egress, allow by source.** The hard part is
the number of ways round, so the guide ends with a checklist.

## 1. Know what you're blocking

Registry domains, by ecosystem. Keep this list in one place (a firewall object group or an FQDN
policy) and review it each quarter: registries add CDNs.

| Ecosystem | Domains |
| --- | --- |
| npm | `registry.npmjs.org`, `registry.yarnpkg.com`, `registry.npmmirror.com`, `npm.pkg.github.com` |
| PyPI | `pypi.org`, `files.pythonhosted.org`, `pypi.python.org` |
| NuGet | `api.nuget.org`, `globalcdn.nuget.org`, `www.nuget.org`, `nuget.pkg.github.com` |
| Maven | `repo.maven.apache.org`, `repo1.maven.org`, `central.sonatype.com`, `plugins.gradle.org`, `jcenter.bintray.com`, `maven.google.com`, `dl.google.com`, `jitpack.io`, `maven.pkg.github.com` |
| Images | `registry-1.docker.io`, `auth.docker.io`, `production.cloudflare.docker.com`, `index.docker.io`, `ghcr.io`, `pkg-containers.githubusercontent.com`, `quay.io`, `cdn*.quay.io`, `mcr.microsoft.com`, `*.data.mcr.microsoft.com`, `registry.k8s.io`, `*.pkg.dev`, `gcr.io`, `public.ecr.aws`, `*.cloudfront.net` used by ECR Public |
| Install routes round the registries | `codeload.github.com`, `objects.githubusercontent.com`, `raw.githubusercontent.com`, `gitlab.com` archive and raw paths, `bitbucket.org` archives, `cdn.jsdelivr.net`, `unpkg.com`, `esm.sh`, `cdnjs.cloudflare.com`, `deno.land`, `jsr.io` |

Also block the registries of ecosystems flock doesn't govern yet (crates.io, RubyGems, Go's
`proxy.golang.org`, Packagist, CocoaPods), or route them through your existing controls: a team
that can't use npm will find another package manager.

## 2. Allow flock, by source

At the egress firewall (or the cloud NAT, or the forward proxy), allow the domains above **only
from flock**:

- **On Kubernetes**, give flock's pods their own egress: a dedicated node pool or an egress gateway
  (Cilium, Istio, Calico, or a cloud NAT on a dedicated subnet) with a fixed source IP, and allow that
  IP. Better still, allow by identity where your firewall can see it: a service account, a workload
  identity, or an mTLS identity at the egress gateway. The Helm chart's `networkPolicy` limits flock's
  own pods to DNS, the database, the identity provider, Trivy and HTTPS out.
- **On VMs**, a dedicated subnet with its own NAT address, allowed by that address.
- **Trivy** needs `mirror.gcr.io` and `ghcr.io` for its vulnerability database: allow them from the
  Trivy server only.
- **flock's own checks** need the advisory feeds: `api.osv.dev`, `www.cisa.gov` and
  `api.first.org` (EPSS), from flock only. With the allowlist mirror on GitHub, flock also needs
  `api.github.com`.

Everything else gets a **deny with logging** for those domains. Logging the denials is how you find
the teams still configured the old way, and the people trying to get round.

## 3. Don't hijack DNS

It is tempting to point `registry.npmjs.org` at flock in internal DNS or `/etc/hosts`. Don't. Clients
check the registry's TLS certificate, so flock would have to present a certificate for a domain it
isn't, which means running your own CA on every machine and every container, and breaking certificate
pinning and signature checks along the way. Configure clients to use flock's own address
([onboarding.md](onboarding.md#client-configuration)), and block the real registries at the egress.

## 4. Close the ways round

| Route | How it gets round | Close it with |
| --- | --- | --- |
| A personal VPN, Tor, or an anonymising proxy | Traffic leaves from somewhere else | Block known VPN and proxy providers and Tor at the egress (most next-generation firewalls have a category for them); block outbound WireGuard, OpenVPN and IPsec except to your own VPN; on managed laptops, stop users installing VPN clients |
| A forward proxy, SSH tunnel or cloud shell | Traffic is relayed out | Allow outbound SSH only to known hosts; block or inspect `CONNECT` on your proxy for registry domains; block cloud shells and dev environments that aren't yours |
| Git dependencies | `npm install github:org/repo`, `pip install git+https://…`, Go modules from Git | Block the archive and raw domains above; in CI, fail lockfiles with `git+` or `github:` sources |
| CDNs | `<script src>` and Deno-style imports from jsDelivr, unpkg, esm.sh | Block them at the egress; bundle front-end code through npm, through flock |
| Tarball URLs | `npm install https://…/x.tgz`, `pip install https://…/x.whl` | The lockfile check in CI (below) refuses any resolved address that isn't flock's |
| Vendored copies | A package copied into the repository | Code review and a secret-scanning-style check for vendored `node_modules`, `site-packages` and `.nupkg` |
| A different registry | A mirror nobody listed | Deny by default: allow only flock's address for package traffic, rather than chasing a block list |

## 5. Laptops off the corporate network

A laptop at home or in a café isn't behind your firewall. Two options, best first:

1. **Always-on VPN** with no split tunnel for registry domains: the device's traffic to the internet
   goes through your egress, so the same rules apply. Most MDM-managed VPN clients (Intune, Jamf, and
   the major vendors) support an always-on, user-can't-disable profile.
2. **A cloud secure web gateway** (an SSE/SASE product) that applies the same destination rules
   wherever the laptop is, with its agent enforced by MDM.

In both cases, deploy the client configuration through MDM so that flock is what the tools use, and
keep developers' local admin rights from turning the agent off.

## 6. CI runners

Build agents are the easiest place to enforce this, and the most important: what CI builds is what
ships.

- **Self-hosted runners** sit in a subnet whose egress allows flock's address and your source control,
  and nothing on the registry list. Ephemeral runners (one job, then destroyed) stop a job leaving a
  changed configuration for the next one.
- **Hosted runners** (GitHub-hosted, GitLab SaaS) have open egress you don't control. Use larger
  runners with a private network and your own egress, or self-hosted runners, for anything that
  installs packages. GitHub's Azure private networking and GitLab's own runners on your network both
  do this.
- **Check the lockfile resolves to flock.** Even with egress locked, a lockfile that names
  `registry.npmjs.org` fails noisily at install, which is the point; failing it at review, with a
  clear message, is kinder. The check is in [onboarding.md](onboarding.md#ci).
- **Use locked installs**: `npm ci`, `pip install --require-hashes`, `dotnet restore --locked-mode`,
  Gradle dependency locking. A locked install never picks a version nobody reviewed.
- **Containers built in CI** pull base images through flock (`FROM flock.example.com/oci/…@sha256:…`),
  and the cluster admits only images from flock (the Kyverno policy in [oci.md](oci.md)).

## 7. Watch for strays

Blocking is half of it. Alerting tells you who still tries:

- **DNS alerting.** Log queries to the registry domains from anything except flock and the Trivy
  server (your resolvers, Route 53 Resolver query logs, Azure DNS analytics, or a DNS firewall), and
  alert on them. A query isn't a download (the firewall stopped it), but it tells you which machine is
  still configured the old way, or is trying to get round.
- **Firewall denials** to the registry list, by source, sent to your SIEM.
- **flock's own signals**: gate refusals (`flock.gateway.decisions` by outcome), the audit trail
  ([insights.md](insights.md), exportable as CSV), and notifications, which flock can send to the
  SIEM as CloudEvents ([notifications.md](notifications.md)).

## Checklist

- [ ] Registry domains for every ecosystem, and the install routes round them, are in one list.
- [ ] The egress allows that list only from flock's source IP or identity, and the Trivy server's.
- [ ] Everything else is denied and logged.
- [ ] No DNS or hosts-file redirection of registry domains.
- [ ] VPN, proxy, Tor and tunnelling routes are blocked; SSH out is limited to known hosts.
- [ ] Managed laptops run an always-on VPN or a secure web gateway that users can't turn off.
- [ ] Client configuration is pushed by MDM, devcontainer images and CI templates.
- [ ] CI runners sit behind the same egress, and fail lockfiles that resolve outside flock.
- [ ] Clusters admit only images from flock, by digest.
- [ ] DNS queries and firewall denials for registry domains alert the security team.
