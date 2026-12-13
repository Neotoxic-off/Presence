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
  idles a borrowed game, which would lock its owner out.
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
    # environment:
    #   AUTO_CLAIM_FREE_GAMES: "true"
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

Open `http://<host>:1010`. The setup wizard first creates the admin account:
it asks for the one-time setup code printed in the container logs
(`docker compose logs presence`, banner "No Presence user exists yet"; a
restart prints a new one). Then it links the first account: scan the QR code
with the Steam mobile app (Steam Guard → scan), pick the games and press
**Start**. Presence keeps the refresh token and renews it, so
it never sees nor stores a password.

To build from source instead: clone the repository, copy `.env.example` to
`.env` and run `docker compose up -d --build`. On **Dokploy**, create a
*Docker Compose* app from this repository, paste `.env.example` into the
*Environment* tab, and deploy.

Users, Discord webhooks and backup / restore live on the **Settings** page.

### Users and roles

- **Admin**: everything, including users, linking and deleting accounts,
  webhooks and backups.
- **Operator**: starts and stops accounts, picks games, goals, card farming
  and claims; reads everything. Nothing destructive or sensitive.
- **Visitor**: read-only view of the Steam accounts linked to them (status,
  games, hours, achievements), without devices, wallet, tokens or security.

An admin creates users from **Settings → Users**; each gets a temporary
password, shown once, and picks their own at the first sign-in.

Lost the admin password? Set `RESET_ADMIN_PASSWORD` (15+ characters, and
`RESET_ADMIN_USER` to pick an admin other than the oldest), restart, sign in
with it and choose a new one, then remove the variable. A value is applied
once: restarting with the same one does not reset again.

Upgrading from a version with `ADMIN_KEY`: the variable is now ignored. On
the first start no user exists, so the wizard asks for the setup code from
the logs; accounts and data stay as they are.

## Configuration

| Variable | Default | Purpose |
|---|---|---|
| `RESET_ADMIN_PASSWORD` | unset | Sets this password on an admin at start-up, once per value (see above) |
| `RESET_ADMIN_USER` | oldest admin | The admin `RESET_ADMIN_PASSWORD` applies to |
| `PRESENCE_PORT` | `1010` | Port of the web UI when built from source (with the image, edit `ports:`) |
| `DISCORD_WEBHOOK_URL` | unset | Legacy: imported once, as the "Default" webhook, on the first start of a version with the Settings page; ignored after that |
| `AUTO_CLAIM_FREE_GAMES` | `false` | Turn auto-add of free games and DLC on from the start (free Points Shop items are always claimed) |
| `PRESENCE_SECRETS_KEY` | generated in `/data/secrets.key` | Encrypts the stored Steam refresh tokens |
| `TRUSTED_PROXIES` | unset (trust none) | Comma-separated addresses or CIDR subnets of your reverse proxies; their `X-Forwarded-For` names the client for the sign-in throttle |

All data lives in the `presence-data` volume.

## Security

- The UI is meant for your LAN. It speaks plain HTTP, so do not expose it to
  the internet. For HTTPS, put a reverse proxy in front that sends
  `X-Forwarded-Proto: https`, and list its address in `TRUSTED_PROXIES`:
  otherwise every client looks like the proxy to the sign-in throttle.
- Passwords are 15 to 128 characters, hashed with PBKDF2-SHA-512 and a
  per-user salt. Login uses a
  random session token in an `httpOnly`, `SameSite=Strict` cookie, with idle
  and absolute expiry; a password or role change signs that user out
  everywhere. Failed sign-ins slow down further tries, per username and per
  client (an IPv6 client by its /64), with a wait that doubles up to one
  minute, never a lockout; each is logged with the name and address. Writes
  are CSRF-checked. Every API route is admin-only unless it declares a
  lower role.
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
cd backend && dotnet run          # API on :1011; prints the first-admin setup code
cd frontend && npm run dev        # UI on :1010
cd backend/tests/Presence.Tests && dotnet test
```

Backend: .NET 10 + [SteamKit2](https://github.com/SteamRE/SteamKit).
Frontend: Next.js, Tailwind CSS and shadcn/ui. CI (GitHub Actions) checks
format, lint and tests on every push and pull request, then publishes the
image from `master` (`latest`), `dev` (`dev`) and `v*` tags.

Branches: `master` and `dev` take no direct push. Work on a branch cut from
`dev`, open a pull request into `dev`, then merge `dev` into `master` with a
pull request (merge commit) to release. Both need a green CI.
