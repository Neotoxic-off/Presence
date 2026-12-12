# Presence

**Your Steam accounts, in-game around the clock, with no game running.**

Presence keeps any number of Steam accounts "In-Game" on the games you pick,
racks up playtime toward your goals, farms trading cards and grabs every
free game the moment it drops. All of it runs from one self-hosted dashboard.

![Dashboard](docs/screenshots/dashboard.png)

## Why Presence

- **Many accounts, many games.** Several games per account, swapped live
  without logging off. Add a custom "now playing" title if you want one.
- **Hour goals.** Set a target per game; a game stops once it hits its target,
  and the account stops once every game is done.
- **Card farming.** Idles the games that still have card drops, one after the
  other, the same way ArchiSteamFarm does.
- **Free games on autopilot.** Spots Steam games and DLC that are 100 % off and
  adds them to every account. Epic Games Store giveaways get an alert too.
- **Achievements and health.** Track progress and pin the next achievement
  you're after. Wallet, VAC bans, limited status and token expiry at a glance.
- **Discord notifications.** Unlocks, new free games, expiring tokens and a
  daily recap, in one webhook or one per account.
- **Human schedules.** Behavior profiles that take breaks like a real player.
- **Zero VAC risk.** No game process ever runs; Presence speaks the Steam
  protocol directly.

![Free games](docs/screenshots/free-games.png)

![Account page](docs/screenshots/account.png)

## Quick start

Presence ships as one Docker container. With Docker Compose:

```bash
cp .env.example .env
# set ADMIN_KEY in .env, e.g. the output of: openssl rand -base64 32
docker compose up -d
```

Open `http://<host>:1010`, sign in with your `ADMIN_KEY`, add an account and
press **Start**. On the first login, approve the sign-in in the Steam mobile
app (or enter a Steam Guard code). Presence then keeps a refresh token, so
restarts need neither the password nor Steam Guard.

On **Dokploy**: create a *Docker Compose* app from this repository, paste
`.env.example` into the *Environment* tab, set `ADMIN_KEY`, and deploy.

Bulk import (CSV lines or maFiles) and backup / restore live on the
**Manage** page.

## Configuration

| Variable | Default | Purpose |
|---|---|---|
| `ADMIN_KEY` | **required** | Login key, at least 16 characters |
| `PRESENCE_PORT` | `1010` | Port of the web UI |
| `DISCORD_WEBHOOK_URL` | unset | Notifications (an account can use its own) |
| `AUTO_CLAIM_FREE_GAMES` | `false` | Turn free-game auto-add on from the start |
| `PRESENCE_SECRETS_KEY` | generated in `/data/secrets.key` | Encrypts stored passwords and secrets |

All data lives in the `presence-data` volume.

## Security

- The UI is meant for your LAN. It speaks plain HTTP, so do not expose it to
  the internet. For HTTPS, put a reverse proxy in front that sends
  `X-Forwarded-Proto: https`.
- Login uses a random session token in an `httpOnly`, `SameSite=Strict`
  cookie. Failed logins are rate-limited and writes are CSRF-checked.
- Passwords and shared secrets are encrypted at rest (AES-256-GCM). Backups
  need the same secrets key to restore elsewhere.

## Development

```bash
cd backend && ADMIN_KEY=<16+ chars> dotnet run   # API on :1011
cd frontend && npm run dev                       # UI on :1010
cd backend/tests/Presence.Tests && dotnet test
```

Backend: .NET 10 + [SteamKit2](https://github.com/SteamRE/SteamKit).
Frontend: Next.js, Tailwind CSS and shadcn/ui.
