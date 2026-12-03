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
`upstream-changed`, `watch-failing`.

## API

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/notifications` | everyone with a role | The newest notifications for you and your roles, and how many are unread |
| `POST /api/v1/notifications/read` | everyone with a role | `{ "ids": [...] }` or `{ "all": true }` |
