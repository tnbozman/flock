# Notifications

flock tells people what happened to the flock that they should know about: in the web app (the
bell in the header, and **Notifications**), and to chat or other systems through webhooks. The
Notifications module listens to the other modules' integration events; nothing calls it directly,
and a notification that can't be sent never fails the change that caused it.

## Who hears what

| Event | Notified |
| --- | --- |
| A version is quarantined (a severe advisory, from a scan or the hourly watch) | The developers whose requests brought it in, everyone in their teams, and cyber leads |
| A version is a lost sheep (deleted or yanked upstream) | The developers whose requests brought it in, everyone in their teams, and those teams' leads |
| A request waits for review (amber or red) | Its team's leads (any team lead when it has no team); red also cyber leads, who must assess it first |
| A request is approved or rejected | The developer who asked |
| Upstream serves different bytes from an approved version's | Cyber leads |
| The watch can't read the advisory feeds | Cyber leads, once when it starts failing |
| A sealed day has failed governance checks | Cyber leads |
| A release upstream fixes a quarantined version (`fix-available`, once per fix, after each successful watch) | The developers whose requests brought it in, and everyone in their teams |
| A scan finds a milder advisory on an approved version, one that doesn't quarantine (`advisory-found`) | Everyone in the teams using it, and developers who asked without a team |
| A cyber lead's risk acceptance ends within `Advisories:ExpiryWarningDays` (14 days) (`risk-expiring`) | Cyber leads |
| A fix in what an application ships goes past its patch window (`fix-overdue`) | Everyone in the owning team, and its leads (every team lead when it has no owner) |

A notification to a role reaches everyone who holds it, and each person marks it read for
themselves. The same notification about the same thing isn't repeated within
`Notifications:RepeatWindow` (a day). A notification to a team reaches whoever is in it when they
look, so someone who joins a team sees what it is still dealing with, and someone who leaves stops
seeing it. Teams come from your identity provider ([provisioning.md](provisioning.md)).

## Webhooks

Each webhook gets every notification, or only the kinds it lists:

```json
"Notifications": {
  "WebBaseUrl": "https://flock.example.com/",
  "Webhooks": {
    "security-channel": { "Url": "https://hooks.slack.com/services/...", "Format": "slack", "Kinds": ["quarantined", "upstream-changed", "watch-failing"] },
    "siem": { "Url": "https://siem.example.com/flock", "Format": "cloudevents" }
  }
}
```

`cloudevents` posts a [CloudEvents 1.0](https://cloudevents.io) structured event
(`application/cloudevents+json`, type `flock.notifications.<kind>.v1`, such as `flock.notifications.quarantined.v1`). `slack` posts a
message with a link back to flock (`WebBaseUrl`). Delivery is retried after 1 minute, 5 minutes, 30
minutes and 2 hours, then given up and logged. Keep webhook URLs secret: they're in configuration,
never in the database or the API.

Kinds: `quarantined`, `lost`, `request-waiting`, `request-approved`, `request-rejected`,
`upstream-changed`, `watch-failing`, `evidence-failed` (a sealed day has a failed check; cyber leads are
told in flock too), `fix-overdue` (a fix in what an application ships went past its patch window; the owning team
is told in flock too), `fix-available`, `advisory-found`, `risk-expiring` (each once per thing: see the table above),
and `evidence-sealed` (a day was sealed: for GRC collectors).
`evidence-sealed` is opt-in: only webhooks that list it get it, so a chat channel isn't told every night.

### Signed webhooks

Give a webhook a `Secret` and flock signs each delivery the [Standard Webhooks](https://www.standardwebhooks.com)
way, so the receiver knows it came from flock and wasn't replayed:

```json
"grc": { "Url": "https://grc.example.com/hooks/flock", "Format": "cloudevents", "Kinds": ["evidence-sealed", "evidence-failed"], "Secret": "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw" }
```

Each request carries `webhook-id` (the same on every retry), `webhook-timestamp` (Unix seconds) and
`webhook-signature`: `v1,` and the base64 HMAC-SHA256 of `{id}.{timestamp}.{body}`, keyed with the
secret's bytes (the base64 after `whsec_`; a secret without the prefix is used as UTF-8 text). Reject a
request whose signature doesn't match, or whose timestamp is more than five minutes old. The Standard
Webhooks libraries verify it in one call. Generate a secret with
`echo "whsec_$(openssl rand -base64 32)"` and keep it with the URL, in configuration or a vault, never in
the database.

Agents ([agents.md](agents.md)) are triggered by these webhooks: give the agent's webhook a `Secret`, list the
kinds it acts on, and have it fetch the details it needs through flock's MCP server. An event carries ids and a
link, never a decision for the agent to take.

## API

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/notifications` | everyone with a role | The newest notifications for you and your roles, and how many are unread |
| `POST /api/v1/notifications/read` | everyone with a role | `{ "ids": [...] }` or `{ "all": true }` |
