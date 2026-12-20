<div align="center">

<img src="docs/icon.png" alt="Presence" width="120" height="120">

# Presence

**Your Steam accounts, in-game around the clock, with no game running.**

[![CI](https://img.shields.io/github/actions/workflow/status/Neotoxic-off/Presence/ci.yml?branch=master&label=CI)](https://github.com/Neotoxic-off/Presence/actions/workflows/ci.yml)
[![Image](https://img.shields.io/badge/ghcr.io-neotoxic--off%2Fpresence-2496ED?logo=docker&logoColor=white)](https://github.com/Neotoxic-off/Presence/pkgs/container/presence)
<br>
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Next.js 16](https://img.shields.io/badge/Next.js-16-000000?logo=nextdotjs&logoColor=white)](https://nextjs.org/)
[![License: MIT](https://img.shields.io/github/license/Neotoxic-off/Presence)](LICENSE)

[Quick start](#quick-start) · [Notifications](#notifications) · [API tokens](#api-tokens) · [Configuration](#configuration) · [Security](#security)

</div>

---

Presence keeps any number of Steam accounts "In-Game" on the games you pick,
racks up playtime toward your goals, farms trading cards, grabs every free
game and DLC the moment it drops, and keeps an eye on each account's security.
All of it runs from one self-hosted, Big Picture-style dashboard.

![Dashboard](docs/screenshots/dashboard.png)

## Highlights

### Idling

- **Many accounts, many games.** Several games per account, swapped live
  without logging off. Custom "now playing" title, and an online status per
  account: human-like, online, away, invisible or offline.
- **Hour goals.** A target per game: a game stops once it hits its target, and
  the account stops once every game is done.
- **Card farming.** Idles the games that still have card drops, one after the
  other, the same way ArchiSteamFarm does. The inventory card counts your
  cards, boosters and gems and estimates their market value.
- **Human schedules.** Behavior profiles that take breaks like a real player.
- **No game process.** Presence speaks the Steam protocol directly; no game is
  ever launched or touched.
- **Live player counts.** "12 k playing" under each game in Now playing.

### Free stuff and the store

- **Free games on autopilot.** Steam games and DLC at 100 % off are added to
  every account in Presence, running or stopped: "Claim all" logs a stopped
  account on just long enough to claim, without showing it in-game. Giveaways
  are found through a logged-on account's own Steam connection (store queries,
  and Steam's change feed within minutes of a promo going live), with the
  public store pages as fallback.
- **Free DLC and Points Shop.** Free DLC of the games an account owns is
  claimed too, at most 40 licences per account per hour. Free Points Shop
  items are claimed daily on every running account, whatever the auto-add
  setting. The account page shows the store region and lists the licences
  Presence added, which you can remove again.
- **Key activation.** Paste up to 10 Steam keys on an account's **Games** tab
  and see, per key, what Steam did: activated (with its games), already owned,
  invalid, already used, region locked or rate limited. Presence stops after 3
  failed keys in a row and pauses that account for an hour, so Steam never
  locks it out. Keys are shown and logged masked, never stored.
- **Wishlist sales.** Each account's wishlist is checked every few hours in its
  own store region; a new discount rings the bell and Discord, with a louder
  alert when a wishlisted game goes 100 % off.
- **Discovery queue.** Cleared on demand, or daily per account (off by
  default). Sale rewards depend on Valve's current rules.

### Account insight and security

- **Account security.** Every device signed in to each account, revoke the ones
  you don't know, and a Discord alert on any new sign-in. Steam Guard, Family
  View, VAC bans, limited status and wallet at a glance.
- **QR sign-in only.** Accounts join by scanning a QR code with the Steam
  mobile app. Presence never asks for, nor stores, a password.
- **Family sharing aware.** Lists your Steam Family and warns when an account
  idles a borrowed game, which would lock its owner out. While a family member
  plays a borrowed game, Presence stops idling it and resumes once they stop;
  members joining or leaving and sharing changes are notified.
- **Level and badges.** Steam level, XP to the next level, the community badge
  and which card sets are complete or partial, with a "level up" alert.
- **Privacy check.** Profile, game details, inventory and friends privacy, and
  a warning when other people cannot see the hours or the inventory.
- **What waits on Steam.** Pending gifts, friend and family invites, trade
  offers and mobile confirmations show as a badge in the accounts table and as
  links to the right Steam page on the account page (counts only, no sender).
- **Patch notes and playtime.** Games played in the last two weeks list their
  last-played date, two-week and total hours; a game patched this week shows
  "Updated", with its patch notes one click away. A game an account idles
  notifies on each new patch.
- **Health tab.** Uptime and reconnects over 7 days, a connected / backing off
  / disconnected timeline, last error, session conflicts, token countdown and
  the last claim.

### Notifications and administration

- **Notifications.** Unlocks, free games, new sign-ins, expiring tokens and a
  daily recap, sent to every integration set on the **Settings** page (up to
  10: Discord, Slack, Microsoft Teams, Telegram, ntfy, Gotify, Pushover or any
  webhook) and listed under the bell in the header. See
  [Notifications](#notifications).
- **Steam's own bell, mirrored.** Each new Steam notification (gift, friend
  invite, trade offer, comment, new item, wishlist sale, family request...)
  becomes one Presence notification on its account; the first read of an
  account is remembered silently, and nothing is marked read on Steam.
- **Pings.** "Card dropped" while farming (at most one per account every 5
  minutes, and the drops left re-read at once), and "New message on
  _account_ from _friend_" for private messages, at most one per conversation
  every 10 minutes. The message text is left out unless the account opts in
  ("Quote private messages in pings"); messages are never marked read.
- **Phone notifications.** Install Presence as an app and get push
  notifications on the phone, Discord or not. Needs HTTPS, see [Phone](#phone).
- **Fleet page.** Admins get a **Fleet** tab: accounts online, the ones that
  need action (expired or expiring token, offline, backing off) linked to
  their Health tab, 7-day uptime and reconnects, last claim, integration
  status, sessions, process uptime and memory. Built in, no Prometheus or
  Grafana.
- **Audit log.** Every change and sign-in, refused ones included: who, with
  which role, from a browser or an API token, what, on which account, and the
  result. Kept 90 days, read-only, admins only.
- **API tokens.** Automate Presence with `curl` or a script: per-user tokens
  capped at the creator's role, with an expiry. See [API tokens](#api-tokens).

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/free-games.png" alt="Free games"></td>
    <td width="50%"><img src="docs/screenshots/account.png" alt="Account page, Security group"></td>
  </tr>
  <tr>
    <td align="center">Free games</td>
    <td align="center">Account page, Security group</td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/fleet.png" alt="Fleet page with the accounts to fix and 7-day uptime"></td>
    <td><img src="docs/screenshots/add-account.png" alt="Add an account with a QR code"></td>
  </tr>
  <tr>
    <td align="center">Fleet page with the accounts to fix and 7-day uptime</td>
    <td align="center">Add an account with a QR code</td>
  </tr>
  <tr>
    <td><img src="docs/screenshots/notifications.png" alt="Notifications under the bell in the header"></td>
    <td><img src="docs/screenshots/settings.png" alt="Settings page with integrations"></td>
  </tr>
  <tr>
    <td align="center">Notifications under the bell in the header</td>
    <td align="center">Settings page with integrations</td>
  </tr>
</table>

## Quick start

Presence ships as one Docker image, `ghcr.io/neotoxic-off/presence`. Save
this as `docker-compose.yml`:

```yaml
services:
  presence:
    image: ghcr.io/neotoxic-off/presence:latest
    restart: unless-stopped
    # environment:
    #   AUTO_CLAIM_FREE_GAMES: "true"
    ports:
      - "1010:1010"
    volumes:
      - presence-data:/data

volumes:
  presence-data:
```

1. Run `docker compose up -d`.
2. Open `http://<host>:1010`. The setup wizard first creates the admin
   account: it asks for the one-time setup code printed in the container logs
   (`docker compose logs presence`, banner "No Presence user exists yet"; a
   restart prints a new one).
3. Link the first account: scan the QR code with the Steam mobile app (Steam
   Guard → scan), pick the games and press **Start**. Presence keeps the
   refresh token and renews it, so it never sees nor stores a password.

Users, integrations and backup / restore live on the **Settings** page.

Update with `docker compose pull && docker compose up -d`. Tags: `latest`
follows `master`; `1.1.0`, `1.1` and `1` pin a version, its minor or its
major; `dev` follows `dev`; and `sha-<commit>` pins one build. What changed
in each version is in [CHANGELOG.md](CHANGELOG.md), and Settings shows the
version you run.

To build from source instead: clone the repository, copy `.env.example` to
`.env` and run `docker compose up -d --build`. On **Dokploy**, create a
*Docker Compose* app from this repository, paste `.env.example` into the
*Environment* tab, and deploy.

## Users and roles

| Role | Can |
|---|---|
| **Admin** | Everything, including users, linking and deleting accounts, integrations and backups. |
| **Operator** | Starts and stops accounts, picks games, goals, card farming and claims; reads everything; holds API tokens. Nothing destructive or sensitive. |
| **Visitor** | Read-only view of the Steam accounts linked to them (status, games, hours, achievements), without devices, wallet, tokens or security. |

An admin creates users from **Settings → Users**; each gets a temporary
password, shown once, and picks their own at the first sign-in. A temporary
password (new user or reset) signs in for 72 hours only; after that Settings →
Users shows it expired, and a reset issues a new one. Admins read
the audit log on **Settings → Audit**, filtered by user or account; each
account page also lists its own entries.

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/users.png" alt="Users on the Settings page"></td>
    <td width="50%"><img src="docs/screenshots/audit.png" alt="Audit log on the Settings page"></td>
  </tr>
  <tr>
    <td align="center">Users on the Settings page</td>
    <td align="center">Audit log on the Settings page</td>
  </tr>
</table>

On a phone, a Visitor sees each linked account's game art first, then its
hours and achievements; the header stays on one line and every control is a
44 px touch target.

<p align="center"><img src="docs/screenshots/visitor-phone.png" alt="Visitor view on a phone" width="390"></p>

**Lost the admin password?** Set `RESET_ADMIN_PASSWORD` (15+ characters, and
`RESET_ADMIN_USER` to pick an admin other than the oldest), restart, sign in
with it within 72 hours and choose a new one, then remove the variable. A value
is applied once: restarting with the same one does not reset again; once it
has expired, restart with a new value.

**Upgrading from a version with `ADMIN_KEY`:** the variable is now ignored. On
the first start no user exists, so the wizard asks for the setup code from the
logs; accounts and data stay as they are.

## Notifications

On **Settings**, press **Add integration**, pick a service and fill in only
what it needs; each field says where to find its value. **Test** sends a
sample message, the switch pauses an integration, and each row shows how its
last delivery went (time, and a short reason such as `HTTP 404` when it
failed). Every notification goes to every enabled integration; one failing
service never holds back the others.

| Service | What it needs | How it looks |
|---|---|---|
| Discord | Channel webhook URL | Rich embeds |
| Slack | Incoming webhook URL (`hooks.slack.com/services/…`) | Block Kit with a colour bar |
| Microsoft Teams | Workflows webhook URL ("Post to a channel when a webhook request is received") | Adaptive Card |
| Telegram | Bot token from @BotFather and a chat id | HTML message with a game art preview |
| ntfy | Server (ntfy.sh or your own), topic, optional access token | Markdown push with priority and click link |
| Gotify | Server and app token | Markdown push with click link and image |
| Pushover | API token and user key | HTML push |
| Webhook | Any URL; signing optional | JSON POST, see [Generic webhook](#generic-webhook) |
| Heartbeat | Ping URL of an uptime monitor (Healthchecks.io, Uptime Kuma push monitor, Better Stack) | No notification: an empty POST every 5 minutes |

A heartbeat tells you when Presence itself is down, which no notification can:
set the monitor's period to 5 minutes and it alerts you when the pings stop.

Discord, Slack, Teams, Telegram and Pushover need https; ntfy, Gotify, the
generic webhook and the heartbeat also accept http, for a server on your LAN. Long messages are
shortened to each service's limits.

### Phone

Each user, visitors included, can get notifications on their phone or
browser: user menu, **Phone notifications**, then turn on, test, done. Each
device picks what it gets: **Problems and goals** (errors and warnings such as
a disconnected account, a re-link needed, a failed claim or an expiring login,
plus reached goals), **Everything** the user may see, or **Off**. A push shows
only the title and the account name, and a tap opens the account. Push comes
in addition to Discord and the other integrations, never instead.

> [!IMPORTANT]
> **HTTPS is required**: browsers refuse push on plain http. Put Presence
> behind a reverse proxy with a real certificate (and list it in
> `TRUSTED_PROXIES`, see [Security](#security)), or use `tailscale serve`.
>
> **iPhone and iPad**: iOS 16.4 or later, and only from the home screen: in
> Safari tap Share, then **Add to Home Screen**, open Presence from there and
> turn notifications on.

<p align="center"><img src="docs/screenshots/phone.png" alt="Phone notifications dialog with two devices" width="70%"></p>

### Generic webhook

<details>
<summary>Payload and signature</summary>

Each notification batch is one `POST` with `Content-Type: application/json`:

```json
{
  "version": 1,
  "source": "presence",
  "sentAt": "2026-12-01T12:00:00.0000000+00:00",
  "notifications": [
    {
      "title": "Portal",
      "description": "Free on **[Epic](https://store.epicgames.com/…)** until 12 Dec 2026, 16:00 UTC.",
      "level": "warning",
      "color": "#E67E22",
      "url": "https://store.steampowered.com/app/400",
      "imageUrl": "https://cdn.akamai.steamstatic.com/steam/apps/400/header.jpg",
      "author": { "name": "alice", "avatarUrl": "https://…", "url": "https://steamcommunity.com/…" },
      "fields": [{ "name": "Hours", "value": "**12**", "inline": true }],
      "footer": "Presence",
      "timestamp": "2026-12-01T12:00:00.0000000+00:00"
    }
  ]
}
```

`level` is `success`, `info`, `warning` or `error`; `description` and field
values are Markdown (`**bold**`, `[text](url)`); `url`, `imageUrl` and
`author` are left out when unset. With **Sign each request** on, Presence
generates a secret, shows it once, and adds
`X-Presence-Signature: sha256=<hex>`: the HMAC-SHA256 of the raw body with
that secret. Compare it in constant time before trusting a request.

</details>

## API tokens

Admins and operators create tokens on **Settings → API tokens**: a name, a
role (at most their own) and an expiry (30, 90, 180 or 365 days). The token,
starting with `prs_`, is shown once. Send it as a bearer header:

```sh
curl -H "Authorization: Bearer prs_..." http://<host>:1010/api/accounts
```

A token acts with the lower of its role and its owner's current role. It stops
working when it expires, is revoked, or its owner changes or resets their
password, changes role or is deleted. A token cannot manage tokens, users,
backups or integrations, link or delete an account, nor change a password:
those need a browser session. Visitors get no tokens.

![API tokens on the Settings page](docs/screenshots/api-tokens.png)

## Configuration

| Variable | Default | Purpose |
|---|---|---|
| `RESET_ADMIN_PASSWORD` | unset | Sets this password on an admin at start-up, once per value (see [Users and roles](#users-and-roles)) |
| `RESET_ADMIN_USER` | oldest admin | The admin `RESET_ADMIN_PASSWORD` applies to |
| `PRESENCE_PORT` | `1010` | Port of the web UI when built from source (with the image, edit `ports:`) |
| `DISCORD_WEBHOOK_URL` | unset | Legacy: imported once, as the "Default" Discord integration, on the first start of a version with the Settings page; ignored after that |
| `AUTO_CLAIM_FREE_GAMES` | `false` | Turn auto-add of free games and DLC on from the start (free Points Shop items are always claimed) |
| `PRESENCE_SECRETS_KEY` | generated in `/data/secrets.key` | Encrypts the stored Steam refresh tokens and integration secrets; at least 32 random characters (`openssl rand -base64 32`), a shorter one logs a warning |
| `BACKUP_DIR` | `/data/backups` | Where the daily backups go (the newest 7 are kept). Mount another disk there, e.g. `- /mnt/nas/presence:/backups` with `BACKUP_DIR=/backups`, to survive losing the data volume |
| `TRUSTED_PROXIES` | unset (trust none) | Comma-separated addresses or CIDR subnets of your reverse proxies; their `X-Forwarded-For` names the client for the sign-in throttle |

All data lives in the `presence-data` volume.

## Security

- **LAN first.** The UI speaks plain HTTP, so do not expose it to the
  internet. For HTTPS, put a reverse proxy in front that sends
  `X-Forwarded-Proto: https`, and list its address in `TRUSTED_PROXIES`:
  otherwise every client looks like the proxy to the sign-in throttle.
- **Passwords and sessions.** Passwords are 15 to 128 characters, hashed with
  PBKDF2-SHA-512 and a per-user salt. Login uses a random session token in an
  `httpOnly`, `SameSite=Strict` cookie, with idle and absolute expiry; a
  password or role change signs that user out everywhere, and Settings →
  Signed in lists each browser (from its User-Agent) to sign one or every
  other out. Failed sign-ins slow
  down further tries, per username and per client (an IPv6 client by its
  /64), with a wait that doubles up to one minute, never a lockout; each is
  logged with the name and address. Writes are CSRF-checked. Every API route
  is admin-only unless it declares a lower role.
- **API tokens.** Stored only as a SHA-256 hash, accepted only in the
  `Authorization` header (never in a URL), and failed tries are slowed like
  sign-ins. Tokens, the audit log and push subscriptions stay out of backups;
  a restore revokes every token.
- **Push.** Push subscriptions and the push signing key are encrypted at rest.
  Pushes go only to the browser push services (Google, Mozilla, Microsoft,
  Apple) and carry the title and account name only. Changing your password or
  signing out other sessions also stops the pushes to the browsers signed
  out; the browser you did it from keeps them.
- **No root.** The container runs as the unprivileged `app` user (uid 1654);
  it starts as root only to hand `/data` and `BACKUP_DIR` to that user.
- **QR only.** Accounts are added only by QR code, approved in the owner's
  Steam mobile app: a leaked password cannot put an account into Presence.
- **Secrets at rest.** Refresh tokens and integration secrets (webhook URLs,
  bot and app tokens, user keys, signing secrets) are encrypted at rest
  (AES-256-GCM). They are never shown again once saved, nor written to the
  logs; posts follow no redirect. Backups carry the integrations (older
  backups still restore) and need the same secrets key to restore elsewhere.
- **Daily backups.** The same archive as the Backup button, written once a day
  to `BACKUP_DIR`, readable by the owner only (mode 600), never with the
  secrets key. One that would not restore is not kept, so a broken store
  cannot push the good copies out. Keep the key somewhere else too.

## Disclaimer

Presence is not affiliated with Valve. Idling and running several accounts may
break the Steam Subscriber Agreement; use it on your own accounts and at your
own risk.

## Development

```bash
cd backend && dotnet run          # API on :1011; prints the first-admin setup code
cd frontend && npm run dev        # UI on :1010
cd backend/tests/Presence.Tests && dotnet test
```

Backend: .NET 10 + [SteamKit2](https://github.com/SteamRE/SteamKit).
Frontend: Next.js, Tailwind CSS and shadcn/ui. CI (GitHub Actions) checks
format, lint and tests on every push and pull request, then publishes the
image from `master` (`latest` and the version in `VERSION`) and `dev` (`dev`).

Branches: `master` and `dev` take no direct push. Work on a branch cut from
`dev`, open a pull request into `dev`, then merge `dev` into `master` with a
pull request (merge commit) to publish `latest`. Both need a green CI. In that
`dev` → `master` pull request, bump `VERSION` (semver) and move the
`[Unreleased]` notes of [CHANGELOG.md](CHANGELOG.md) under a new
`## [X.Y.Z] - YYYY-MM-DD` section: CI fails without one.

## License

[MIT](LICENSE)
