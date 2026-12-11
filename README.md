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

The app has no login of its own. Access is controlled by a self-hosted
[Pangolin](https://github.com/fosrl/pangolin) on the LAN, in its "without
tunneling" mode: no gerbil, no newt, nothing in the cloud. Pangolin runs as its
own deployment (e.g. on Dokploy) and its Traefik reaches the frontend over the
shared external Docker network `dokploy-network`. Ports 1010 and 1011 are
bound to `127.0.0.1`, so nothing on the LAN reaches the app directly.

1. Deploy this compose on the same Docker host as Pangolin. On Dokploy, keep
   **Isolated Deployments off** for it: otherwise Dokploy puts it on its own
   network that Pangolin's Traefik cannot see. Outside Dokploy, create the
   network once: `docker network create dokploy-network`, and attach
   Pangolin's Traefik to it.
2. In Pangolin, create an HTTP resource on its **Local** site, target
   `http://presence-frontend:1010`, hostname e.g. `presence.home.arpa`
   (resolved by your local DNS or hosts file).
3. Keep the resource's authentication (Pangolin SSO) **on**, and allow only
   your own users or roles. Set `flags.disable_signup_without_invite: true` in
   Pangolin's `config.yml`.
4. Set `ALLOWED_HOSTS` (`.env`, or Dokploy's Environment tab) to that hostname,
   keeping the local names (`localhost,127.0.0.1,presence.home.arpa`), then
   redeploy. The frontend's `/api` proxy answers 403 to any
   other `Host`, and to a POST / PUT / PATCH / DELETE whose `Origin` (or
   `Referer`) is not in that list. Ports are ignored. The backend accepts only
   `localhost`, `127.0.0.1` and `backend` as `Host`, and answers 403 to any
   POST / PUT / PATCH / DELETE carrying an `Origin` header or a
   `Sec-Fetch-Site` other than `same-origin` / `none` (the frontend proxy
   forwards neither), and `/api/restore` takes only `application/zip`. Together
   this blocks DNS rebinding and CSRF on both ports (1010 and 1011), which the
   app no longer stops with a login.

> **Warning:** a resource made public in Pangolin (authentication off) exposes
> every stored Steam credential to anyone with the URL. Never turn it off.

Never route the backend (1011) through Pangolin: it has no authentication at
all. Only the frontend joins `dokploy-network`; the backend sits on the
`internal` network, so a resource targeting `backend:1011` cannot reach it.

On the host itself, `http://localhost:1010` stays reachable without Pangolin,
for local use and `npm run dev`.

## How it works

```
browser ──> Pangolin (SSO, LAN) ──dokploy-network──> presence-frontend (Next.js :1010) ──/api proxy route──> backend (.NET :1011)
                                                                                                             └─> Steam network (one client per account)
```

The frontend proxies `/api/*` to the backend at request time (route handler,
not build-time rewrites), so `BACKEND_URL` works in the standalone Docker
image and no CORS is involved. The backend is also published on
`127.0.0.1:1011` so a locally running `npm run dev` can reach it.

## REST API (backend)

| Method | Route | Action |
|---|---|---|
| GET | `/api/accounts` | List accounts with live status |
| POST | `/api/accounts` | Add account |
| PUT | `/api/accounts/{username}` | Update password / guard code / app id / auto-start — a game change is applied to the live session, `appId: 0` removes the game |
| DELETE | `/api/accounts/{username}` | Stop, delete account + its token |
| POST | `/api/accounts/{username}/start` | Start the worker |
| POST | `/api/accounts/{username}/stop` | Stop the worker |
| POST | `/api/accounts/{username}/licenses` | Claim the free licenses of the announced games (or of `appIds`); sweep giveaways fall back to the store |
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
| `ALLOWED_HOSTS` | `localhost,127.0.0.1` | Hostnames the frontend `/api` proxy accepts in `Host` and `Origin` (add the Pangolin domain) |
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
  (`is_free`, or a 100 % discount); a promotion also keeps its free package id
  (the `package_groups` sub at price 0). Results are cached in
  `/data/free-games.json` and new ones are announced on Discord. Every listed
  game is offered to `RequestFreeLicense`, one app per request (a batch carries
  a single result code, so one bad id used to bury the rest), and a grant counts
  whether Steam answers with the app or with the package that carries it.
- The client session refuses free-to-keep promotions, so a refused promotion
  with a free package is claimed the way the store's button does it:
  `POST store.steampowered.com/freelicense/addfreelicense/{sub}` over a web
  session (an access token minted from the stored refresh token, sent as the
  `steamLoginSecure` cookie with a random `sessionid`; kept in memory only, never
  logged, stored or returned). It counts as added only once the package shows up
  in the account's license list; otherwise the per-game reason says why
  (already owned, refused, rate limited, not shown yet). A promotion without a
  free package is badged **store only**. This applies to the *Free right now*
  claim, the per-account claim and auto-add.
- **Auto-add** (checkbox on the *Free right now* card, persisted in
  `/data/free-games-settings.json`, initial value from `AUTO_CLAIM_FREE_GAMES`):
  every sweep that turns up a game which wasn't free before claims it on all
  accounts that are logged on at that moment. Stopped accounts are not queued —
  they get nothing until you claim manually.
- **Free on other stores** (dashboard card, `GET /api/free-games/other`): the
  Epic Games Store's public `freeGamesPromotions` feed is read every hour,
  running and upcoming giveaways are listed, and each one is announced on
  Discord once, when it starts. Alerts only: nothing is claimed and no store
  login is used. Cached in `/data/free-games-other-stores.json`
  (`OTHER_STORES_FREE_GAMES_PATH`). GOG is not covered: it has no public
  giveaway feed, only a homepage banner.
- **Card drops** (toggle per account, Games tab): the worker reads the
  account's badges page (`/profiles/{steamid64}/badges/?l=english`, up to 10
  pages) through the same web session and announces the games with card drops
  remaining, up to Steam's 32-game limit, swapped live. It re-checks every
  20-30 min, drops a game at 0 remaining, and at 0 overall says so (event +
  Discord) and hands the announced set back to the configured games and their
  goals. While it farms, it decides the announced set; hour goals wait.
- **Changing the emulated game is live**: saving the catalog swaps the announced
  games on the running session (`ClientGamesPlayed` is re-sent), so no logoff /
  relogon and no fresh Steam authentication. Time banked so far is credited to
  the games announced until then, and the achievements / Steam playtime of the
  old game are dropped. Deselecting everything removes the game (`appId: 0`) and
  stops that account's presence.
- **Custom in-game title** (edit form, max 64 characters, empty = off): the
  text is sent as a non-Steam shortcut entry next to the real apps in
  `ClientGamesPlayed` (ASF's `CustomGamePlayedWhileIdle` technique), so the
  profile shows it while the real games keep collecting playtime. A change is
  applied live, like a game swap.
- **Account health**: wallet balance, VAC bans and limited status come from
  the logged-on session (no extra secrets) and show as pills on the account
  page. A new VAC ban or the account turning limited is posted to Discord once;
  the first reading after a start is only the baseline. The daily recap lists
  the wallet (with its change since the previous recap), bans, limited status
  and token expiry.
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
