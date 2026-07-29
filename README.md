# Presence

Shows Steam accounts as "In-Game" without launching any game. Multiple accounts,
one game per account, managed from a web UI. Everything runs in Docker Compose.

- **backend/** — .NET 10 minimal API + [SteamKit2](https://github.com/SteamRE/SteamKit).
  One Steam client worker per account, Serilog logging.
- **frontend/** — Next.js (TypeScript) + Tailwind CSS v4 + shadcn/ui.
  Add / edit / delete / start / stop accounts, live status polling.

## Quick start

```bash
docker compose up -d --build
```

Open **http://localhost:1010**, add an account (username + password + game),
press Start. On the first login approve the sign-in in the Steam mobile app,
or edit the account with a fresh Steam Guard code and start again.

After the first login a refresh token is stored in the `presence-data` volume:
restarts need neither passwords nor Steam Guard.

## Tests

```bash
cd backend/tests/Presence.Tests && dotnet test
```

Covers the parts that fail silently: the achievement schema parser (binary
KeyValues, unlock bits, progress counters), the behavior schedules (stability,
midnight spillover), the goal sanitizer, the bulk-import parser, the stats
store (deferred writes, monthly compaction) and the token expiry reader.

## Authentication

Set `ADMIN_KEY` in the repo-root `.env` (loaded by the backend container).
The web UI then shows a login page; the key is checked by the backend on every
`/api` request (constant-time compare) and kept in an httpOnly cookie for
30 days. Without `ADMIN_KEY` the API is open — fine for local dev only,
especially since the backend port (1011) is published on the host.

## How it works

```
browser ──> frontend (Next.js :1010) ──/api proxy route──> backend (.NET :1011)
                                                              └─> Steam network (one client per account)
```

The frontend proxies `/api/*` to the backend at request time (route handler,
not build-time rewrites), so `BACKEND_URL` works in the standalone Docker
image and no CORS is involved. The backend is also published on
`localhost:1011` so a locally running `npm run dev` can reach it.

## REST API (backend)

| Method | Route | Action |
|---|---|---|
| GET | `/api/accounts` | List accounts with live status |
| POST | `/api/accounts` | Add account |
| PUT | `/api/accounts/{username}` | Update password / guard code / app id / auto-start — a game change is applied to the live session, `appId: 0` removes the game |
| DELETE | `/api/accounts/{username}` | Stop, delete account + its token |
| POST | `/api/accounts/{username}/start` | Start the worker |
| POST | `/api/accounts/{username}/stop` | Stop the worker |
| POST | `/api/accounts/{username}/licenses` | Claim the free-to-play licenses of the announced games (or of `appIds`) |
| GET | `/api/free-games` | Games that cost nothing right now, from the store sweep |
| POST | `/api/free-games/refresh` | Run a sweep now instead of waiting for the cycle |
| POST | `/api/free-games/claim` | Claim every currently-free game on one account |
| POST | `/api/accounts/import` | Bulk-create accounts from pasted CSV lines and/or maFiles |
| GET | `/api/backup` | Download a zip of accounts, goals, stats, events and tokens |
| POST | `/api/restore` | Restore such a zip (stops the workers, then restarts them) |
| GET | `/api/apps/search?query={name}` | Search Steam apps by name (Steam store search) |

## Environment variables

Accounts are managed entirely from the web UI; a `.env` at the repo root
(loaded by the backend container) only configures the app itself:

| Variable | Default | Purpose |
|---|---|---|
| `ADMIN_KEY` | — | Admin key for the web UI / API. Unset = no auth (dev only) |
| `TOKEN_DIR` | `/data/tokens` | Token storage directory |
| `ACCOUNTS_PATH` | `/data/accounts.json` | Account store location |

## Backend architecture

| Component | Responsibility |
|---|---|
| `Accounts/AccountRecord` | One account + its app id + auto-start flag |
| `Accounts/IAccountRepository` → `JsonFileAccountRepository` | Account persistence (data volume) |
| `Authentication/ITokenStore` → `FileTokenStore` | Per-account refresh token persistence |
| `Authentication/SteamGuardAuthenticator` | Headless Steam Guard (code or mobile approval) |
| `Authentication/IRefreshTokenProvider` → `RefreshTokenProvider` | Stored token or credential auth |
| `Steam/IGamePresenceAnnouncer` → `GamePresenceAnnouncer` | Persona state + `ClientGamesPlayed` |
| `Steam/SteamPresenceWorker` | One Steam client lifecycle, status reporting |
| `Steam/PresenceManager` | Start / stop / status of all workers |
| `Api/AccountEndpoints` | Minimal API surface |

## Notes

- Every announced game collects Steam playtime at the same time, so emulated
  time is credited to all of them. Each game can carry its own hour goal
  (Account → Games): a game that reaches it stops being announced, and the
  account stops once they all have.
- Achievements unlocked while a session is live are posted to Discord, one
  embed each (rarity + overall progress); the first read after a start only
  records the baseline.
- The stored refresh token's expiry is surfaced in the UI (pill + banner) and
  warned about once on Discord within 7 days of expiry. Store a password and a
  shared secret so re-auth happens without you.
- Free-to-play games can be added to an account from its Games tab: only the
  announced app ids are requested (`RequestFreeLicense`), nothing is scanned,
  and Steam grants the ones that are actually free.
- Valve publishes no "went free" feed, so the dashboard's **Free right now**
  card comes from a sweep of the store's own search (price filter free +
  specials) every 6 h, each candidate confirmed against `appdetails`
  (`is_free`, or a 100 % discount). Results are cached in `/data/free-games.json`
  and new ones are announced on Discord. Every listed game is offered to
  `RequestFreeLicense`, one app per request (a batch carries a single result
  code, so one bad id used to bury the rest), and a grant counts whether Steam
  answers with the app or with the package that carries it. Steam replies
  "OK, nothing granted" both for a game already owned and for a free-to-keep
  promotion it only hands out from the store page, so the claim endpoint — which
  knows `is_free` from the sweep — names the reason per game: the promotions are
  badged **store only** and reported as skipped, never counted as added.
- **Auto-add** (checkbox on the *Free right now* card, persisted in
  `/data/free-games-settings.json`, initial value from `AUTO_CLAIM_FREE_GAMES`):
  every sweep that turns up a game which wasn't free before claims it on all
  accounts that are logged on at that moment. Stopped accounts are not queued —
  they get nothing until you claim manually.
- **Changing the emulated game is live**: saving the catalog swaps the announced
  games on the running session (`ClientGamesPlayed` is re-sent), so no logoff /
  relogon and no fresh Steam authentication. Time banked so far is credited to
  the games announced until then, and the achievements / Steam playtime of the
  old game are dropped. Deselecting everything removes the game (`appId: 0`) and
  stops that account's presence.
- **Demo account**: open the UI with `?demo=1` to add an offline fake account
  (`?demo=0` removes it, the choice is remembered). It is built in the browser,
  never reaches the backend, and its buttons do nothing — it exists to see every
  view filled without a Steam account. Rows carry a "Demo" pill.
- Notifications go to `DISCORD_WEBHOOK_URL`, unless an account carries its own
  webhook (edit form) — useful to split channels across many accounts.
- Manage → Bulk import creates accounts from `username,password,shared_secret`
  lines and/or maFiles; a maFile and a CSV line for the same account are merged.
- Manage → Backup downloads/restores a zip of the data volume (accounts, goals,
  stats, events, tokens — not artwork). It holds credentials: with
  `PRESENCE_SECRETS_KEY` set they stay encrypted, and restoring them elsewhere
  needs the same key.
- Playtime is written to disk in a 30 s window instead of on every commit, and
  day buckets older than 90 days are folded into one bucket per month.
- No game process runs: no VAC risk (VAC only scans the real game process).
- One "in-game" session per account: launching a real game elsewhere overrides
  that account's presence (it comes back on reconnect).
- Steam playtime accumulates on every running account.
- Passwords are stored in the data volume to allow re-authentication; protect
  that volume, or clear the password from the UI once a token is stored.
