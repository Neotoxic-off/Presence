# Presence

**Your Steam accounts, in-game around the clock, with no game running.**

Presence keeps any number of Steam accounts "In-Game" on the games you pick,
racks up playtime toward your goals, farms trading cards, grabs every free
game and DLC the moment it drops, and keeps an eye on each account's security.
All of it runs from one self-hosted, Big Picture-style dashboard.

![Dashboard](docs/screenshots/dashboard.png)

## Why Presence

- **Many accounts, many games.** Several games per account, swapped live
  without logging off. Custom "now playing" title, and an online status per
  account: human-like, online, away, invisible or offline.
- **Hour goals.** Set a target per game; a game stops once it hits its target,
  and the account stops once every game is done.
- **Card farming.** Idles the games that still have card drops, one after the
  other, the same way ArchiSteamFarm does. The inventory card counts your
  cards, boosters and gems and estimates their market value.
- **Free stuff on autopilot.** Steam games and DLC at 100 % off are added to
  every account in Presence, running or stopped: "Claim all" logs a stopped
  account on just long enough to claim, without showing it in-game. Free
  Points Shop items are claimed daily on every running account, whatever the
  auto-add setting.
- **Account security.** See every device signed in to each account, revoke the
  ones you don't know, and get a Discord alert on any new sign-in. Steam Guard,
  Family View, VAC bans, limited status and wallet at a glance.
- **Family sharing aware.** Lists your Steam Family and warns when an account
  idles a borrowed game, which would lock its owner out. While a family member
  plays a borrowed game, Presence stops idling it and resumes once they stop;
  members joining or leaving and sharing changes are notified.
- **Level and badges.** Steam level, XP to the next level, the community badge
  and which card sets are complete or partial, with a "level up" alert.
- **Privacy check.** Shows the profile, game details, inventory and friends
  privacy, and says when other people cannot see the hours or the inventory.
- **Discovery queue.** Clears the store's discovery queue on demand, or daily
  per account (off by default). Sale rewards depend on Valve's current rules.
- **Live player counts.** "12 k playing" under each game in Now playing.
- **QR sign-in only.** Accounts join by scanning a QR code with the Steam
  mobile app. Presence never asks for, nor stores, a password.
- **Notifications.** Unlocks, free games, new sign-ins, expiring tokens and a
  daily recap, posted to every Discord webhook set on the **Settings** page (up
  to 10) and listed under the bell in the header.
- **Human schedules.** Behavior profiles that take breaks like a real player.
- **No game process.** Presence speaks the Steam protocol directly; no game
  is ever launched or touched.

![Free games](docs/screenshots/free-games.png)

![Account page, Steam tab](docs/screenshots/account.png)

![Add an account with a QR code](docs/screenshots/add-account.png)

![Notifications under the bell in the header](docs/screenshots/notifications.png)

![Settings page with Discord webhooks](docs/screenshots/settings.png)

## Quick start

Presence ships as one Docker image, `ghcr.io/neotoxic-off/presence`, for
amd64 and arm64. Save this as `docker-compose.yml`:

```yaml
services:
  presence:
    image: ghcr.io/neotoxic-off/presence:latest
    restart: unless-stopped
    environment:
      # Required. Replace it with the output of: openssl rand -base64 32
      # (the app refuses to start with this placeholder).
      ADMIN_KEY: change-me-to-a-long-random-key
      # AUTO_CLAIM_FREE_GAMES: "true"
    ports:
      - "1010:1010"
    volumes:
      - presence-data:/data

volumes:
  presence-data:
```

Then run `docker compose up -d`. Update with
`docker compose pull && docker compose up -d`.

Tags: `latest` follows `master`, `1.2.3` and `1.2` follow release tags, and
`sha-<commit>` pins one build.

Open `http://<host>:1010`, sign in with your `ADMIN_KEY`, press **Add account**
and scan the QR code with the Steam mobile app (Steam Guard → scan). Pick the
games and press **Start**. Presence keeps the refresh token and renews it, so
it never sees nor stores a password.

To build from source instead: clone the repository, copy `.env.example` to
`.env`, set `ADMIN_KEY` and run `docker compose up -d --build`. On **Dokploy**,
create a *Docker Compose* app from this repository, paste `.env.example` into
the *Environment* tab, set `ADMIN_KEY`, and deploy.

Discord webhooks and backup / restore live on the **Settings** page.

## Configuration

| Variable | Default | Purpose |
|---|---|---|
| `ADMIN_KEY` | **required** | Login key, at least 16 characters |
| `PRESENCE_PORT` | `1010` | Port of the web UI when built from source (with the image, edit `ports:`) |
| `DISCORD_WEBHOOK_URL` | unset | Legacy: imported once, as the "Default" webhook, on the first start of a version with the Settings page; ignored after that |
| `AUTO_CLAIM_FREE_GAMES` | `false` | Turn auto-add of free games and DLC on from the start (free Points Shop items are always claimed) |
| `PRESENCE_SECRETS_KEY` | generated in `/data/secrets.key` | Encrypts the stored Steam refresh tokens |

All data lives in the `presence-data` volume.

## Security

- The UI is meant for your LAN. It speaks plain HTTP, so do not expose it to
  the internet. For HTTPS, put a reverse proxy in front that sends
  `X-Forwarded-Proto: https`.
- Login uses a random session token in an `httpOnly`, `SameSite=Strict`
  cookie. Failed logins are rate-limited and writes are CSRF-checked.
- Accounts are added only by QR code, approved in the owner's Steam mobile
  app: a leaked password cannot put an account into Presence.
- Refresh tokens and Discord webhook URLs are encrypted at rest (AES-256-GCM).
  A webhook URL is never shown again once saved. Backups need the same secrets
  key to restore elsewhere.

## Disclaimer

Presence is not affiliated with Valve. Idling and running several accounts
may break the Steam Subscriber Agreement; use it on your own accounts and at
your own risk.

## Development

```bash
cd backend && ADMIN_KEY=<16+ chars> dotnet run   # API on :1011
cd frontend && npm run dev                       # UI on :1010
cd backend/tests/Presence.Tests && dotnet test
```

Backend: .NET 10 + [SteamKit2](https://github.com/SteamRE/SteamKit).
Frontend: Next.js, Tailwind CSS and shadcn/ui. CI (GitHub Actions) checks
format, lint and tests on every push and pull request, then publishes the
image from `master` (`latest`), `dev` (`dev`) and `v*` tags.

Branches: `master` and `dev` take no direct push. Work on a branch cut from
`dev`, open a pull request into `dev`, then merge `dev` into `master` with a
pull request (merge commit) to release. Both need a green CI.
