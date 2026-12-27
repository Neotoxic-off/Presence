# Changelog

What changed in each version of the `ghcr.io/neotoxic-off/presence` image.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/)
and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Copy invite in the temporary password dialog: one ready-to-send message
  with the sign-in address, the username, the temporary password and a line
  saying they choose their own password at the first sign-in. Works over
  plain HTTP too.
- Settings → Users shows when each user last signed in, or Never. The time
  stays after they sign out. After the update, a user with no session left
  shows Never until their next sign-in.

### Fixed

- Copy on a temporary password or a new API token works over plain HTTP on
  the LAN, and says "Copied" on the button: the confirmation used to sit
  behind the dialog, so Copy looked dead.
- An account that Steam drops during an outage shows "Steam unavailable: ...,
  retrying" instead of a bare "Logged off: ServiceUnavailable".
- An account no longer stays on Authenticating forever when Steam refuses or
  ignores a logon without closing the connection: after 60 seconds Presence
  drops it and tries again.
- Changing your own password could sign you out right after it said
  "Password changed": a request of the same browser landing at that moment
  (the live account list checks the session every second) ended the
  session. The change and the move of this session onto the new password
  now happen in one step; your other sessions still end.
- The first password change after a temporary password asks for the
  "Temporary password" (the one your admin gave you), not the "Current
  password". Password managers save the new password under your username,
  and every password field has a show/hide button to check what you typed.

### Security

- A huge request can no longer exhaust the frontend's memory and take the
  container down: API calls stream to the backend, whose size limits apply,
  and sign-in and first-admin bodies over 8 KiB get a 413 before any read.
- No other site can show Presence in a frame (clickjacking), and browsers no
  longer guess a response's type: every page and API answer carries
  `Content-Security-Policy: frame-ancestors 'none'`, `X-Frame-Options: DENY`
  and `X-Content-Type-Options: nosniff`.
- A temporary password from Settings → Users (new user or reset) signs in
  for 72 hours only: a forgotten one can no longer be used weeks later.
  After that, sign-in answers like a wrong password and Settings → Users
  shows it expired; a reset issues a new one. A `RESET_ADMIN_PASSWORD` value
  expires the same way, and existing users load unchanged.
- Changing your own password, signing out every other session or signing
  out one session from Settings → Signed in now also stops the phone
  notifications to the browsers signed out: before, a signed-out phone kept
  getting pushes. The browser you did it from keeps its own, with its
  setting: each browser ties its device to its current session when Presence
  opens, also after signing in again.

## [1.1.0] - 2026-12-18

### Added

- Daily backups on the server: the same archive as the Backup button, once a
  day, the newest 7 kept, in `BACKUP_DIR` (default `/data/backups`; mount
  another disk there to survive losing the volume). Readable by the owner
  only, never with the secrets key, and one that would not restore is not
  kept. Settings → Backup shows the last one.
- Start all and Stop all on the Accounts page. Start all starts every stopped
  account that has a game, a few seconds apart like at start-up, since Steam
  limits logons from one address.

- A game bought in the last 14 days shows a Refundable warning in Hour
  goals: Steam refunds a game played under 2 hours, so idling it past that
  ends the refund. Presence warns and keeps idling it.
- A notification, in the bell or as a push, opens the account on the tab
  where its fix or its detail is (Health for a failed logon, Security for a
  new sign-in, and so on), not on its overview.
- Hour goals show when they should be reached ("done in ~4 d"), from the
  in-game hours the account's behavior profile gives over the next days.
- Every row under "needs you" on Home has a button: Re-link for a bad token,
  Start again for a worker in error, else Health.
- Heartbeat integration: Presence posts to an uptime monitor's ping URL
  (Healthchecks.io, Uptime Kuma, Better Stack) every 5 minutes, so you hear
  when Presence itself stops. It gets no notification.
- Settings → Signed in lists the browsers signed in as you (browser, system,
  when signed in and last seen) and signs one or every other out. API tokens
  cannot do it.

### Security

- A `PRESENCE_SECRETS_KEY` shorter than 32 characters logs a warning at
  start: a stolen backup could be decrypted by guessing it. It still starts.
- Next.js 16.5.3, with the December 2026 security release (Image
  Optimization denial of service, among others).
- API tokens can no longer manage integrations (webhooks), link an account
  by QR code or delete an account: those need a browser session. A leaked
  Admin token could otherwise add a webhook that outlives it and sends Steam
  chat text out. **Breaking** for scripts that used a token for these.

### Fixed

- A user with a temporary password (new user, admin reset) could not change
  it: sign-in sent them to the setup page, where every call answered "change
  your password first". Sign-in now finds the dashboard, and the setup page
  asks for the new password itself.
- A notification an integration rate-limits (HTTP 429, as Discord does past
  5 posts in 2 seconds to one webhook) is sent again after the wait the
  service asks for, up to 3 times, instead of being lost. A wait over a
  minute still fails the post.
- A crash or a full disk while saving can no longer wipe the account list,
  a refresh token or the playtime stats: every file is written whole or not
  at all, and a failed restore leaves the data folder as it was.
- A game whose name lookup failed once (rate limit, timeout) no longer shows
  no name for good; the lookup is retried an hour later.
- When Steam limits logons from this address (`RateLimitExceeded`,
  `AccountLoginDeniedThrottle`), an account waits 30 to 60 minutes before
  trying again instead of retrying every few minutes, which only extended the
  limit, and sends one orange "Logons limited" alert per episode instead of a
  red "Logon failed" on every retry.

### Changed

- Home and Fleet count "needs you" with one rule: a bad or dying token, a
  worker in error, or Family View. Fleet no longer lists an account stopped on
  purpose, paused or reconnecting as Offline, and now lists missing tokens and
  workers in error.
- The container runs as the unprivileged `app` user (uid 1654) instead of
  root. On start it hands `/data` and `BACKUP_DIR` to that user once, so an
  existing volume keeps working. A `BACKUP_DIR` on a share that refuses
  `chown` must be writable by uid 1654.
- The healthcheck asks the backend (`/api/health`, through the frontend), so a
  hung backend turns the container unhealthy instead of staying green.
- SteamKit2 3.5.0, which fixes a crash or disconnect when several requests
  are sent at once on an encrypted connection, as Presence does on every
  logon. Serilog.AspNetCore 10.0.0.

## [1.0.0] - 2026-12-13

First numbered version.

### Added

- Idle many games on many Steam accounts at once, with hour goals, card
  farming, a custom "now playing" title and an online status per account.
- Behavior profiles that take breaks like a real player, each showing its
  in-game hours per day.
- Accounts join by QR code from the Steam mobile app only; no password is
  asked for or stored.
- First-run setup wizard, with the disclaimer to accept.
- Users and roles: Admin, Operator and Visitor.
- Account tools: a checklist, profile edit, re-link and credential alerts.
- Free Steam games, free DLC and free Points Shop items claimed
  automatically, and the licences Presence added can be removed again.
- Steam key activation, pending items, card drop and private message pings,
  and Steam's own notification bell mirrored.
- Steam level, badges, Steam Family, discovery queue, privacy check and live
  player counts.
- Wishlist sales, patch notes, recent playtime and a connection Health tab.
- Notifications to Discord, Slack, Microsoft Teams, Telegram, ntfy, Gotify,
  Pushover or any webhook.
- Installable app with push notifications on the phone.
- Fleet page for admins, with built-in metrics.
- API tokens per role, and an audit log of every change and sign-in.
- Account avatars and game art on every page.
- The Presence version is shown on the Settings page, linked to this
  changelog.

### Changed

- New look: near-black theme, smoother page transitions and a better phone
  layout.
- The account page now has a sidebar.
- New app icon, also used in the Discord embed footer.

### Fixed

- A Steam outage at sign-in is retried instead of being reported as a
  failure.
- Dropdown lists and checkboxes follow the theme, and the header no longer
  shifts between pages.
- Several page-level visual glitches (bell, audit log, home, Fleet,
  Settings).
- Profile hours per day follow your own time zone, not UTC.
- The audit log names the user, token or integration an action was about.
- Every control on the account page is large enough to tap on a phone.
