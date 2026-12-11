# Presence

Shows Steam accounts as "In-Game" without launching any game. Multiple accounts,
one game per account, managed from a web UI. The app runs in one Docker
container (Compose service `presence`), behind a self-hosted
[Pangolin](https://github.com/fosrl/pangolin) (1.28.3) in the same compose:
LAN only, nothing in the cloud.

- **backend/** — .NET 10 minimal API + [SteamKit2](https://github.com/SteamRE/SteamKit).
  One Steam client worker per account, Serilog logging.
- **frontend/** — Next.js (TypeScript) + Tailwind CSS v4 + shadcn/ui.
  Add / edit / delete / start / stop accounts, live status polling.

## Setup (Dokploy, LAN only)

The compose runs three services as one Dokploy deployment:

| Service | Role | Networks | Host ports |
|---|---|---|---|
| `presence` | the app | `presence` | none |
| `pangolin-server` | Pangolin dashboard, API, SSO | `pangolin` | none |
| `pangolin-traefik` | TLS, Pangolin's SSO check (badger), routing | `pangolin`, `presence` | 8880 (redirect), 8443 (HTTPS) |

Pangolin runs ["without tunneling"](https://docs.pangolin.net/self-host/advanced/without-tunneling):
no gerbil, no newt. Its Traefik is the only way in, and two locks stand in
front of the accounts: the Pangolin login, then Presence's own `ADMIN_KEY`
login. Pangolin's files live in `pangolin/` (nothing secret); the server
secret is an environment variable and the certificate a Dokploy File Mount.

Do these steps in order.

### 1. DNS or hosts entries

Point both names at the Dokploy host's LAN IP (here `192.168.1.10`), either in
the LAN's DNS server (router, Pi-hole, AdGuard) or in the hosts file of each
device that opens the app (`/etc/hosts`, `C:\Windows\System32\drivers\etc\hosts`):

```
192.168.1.10  pangolin.home.arpa
192.168.1.10  presence.home.arpa
```

Without these entries the browser shows `DNS_PROBE_FINISHED_NXDOMAIN`.

### 2. Certificate (mkcert)

On one trusted machine, install [mkcert](https://github.com/FiloSottile/mkcert)
and create the local CA:

```sh
mkcert -install
mkcert -CAROOT    # folder holding rootCA.pem and rootCA-key.pem
```

Install `rootCA.pem` (never `rootCA-key.pem`) as a trusted root on each device
that opens the app. Keep `rootCA-key.pem` private: whoever holds it can
impersonate any site for those devices. Then create one certificate that lists
both names explicitly:

```sh
mkcert -cert-file cert.pem -key-file key.pem pangolin.home.arpa presence.home.arpa
```

No wildcard: `home.arpa` is on the
[Public Suffix List](https://publicsuffix.org/list/public_suffix_list.dat), and
browsers reject `*.home.arpa`.

### 3. Dokploy

1. Create a **Docker Compose** app from this repository, compose path
   `./docker-compose.yml`.
2. **Environment** tab: paste `.env.example`, then set `ADMIN_KEY`
   (`openssl rand -base64 32`) and `PANGOLIN_SERVER_SECRET`
   (`openssl rand -base64 48`). Keep `PANGOLIN_HTTP_PORT=8880` and
   `PANGOLIN_HTTPS_PORT=8443` unless taken; a new HTTPS port also goes into
   `app.dashboard_url` in `pangolin/config.yml`. The `presence` container
   receives only its own variables, never the Pangolin secret.
3. **Advanced > Volumes**: add two File Mounts, `certs/cert.pem` and
   `certs/key.pem`, with the content of the mkcert files. Dokploy writes them to
   `../files/certs/`, which Traefik mounts read-only.
4. Add no domain in Dokploy: Dokploy's Traefik would route to Presence around
   Pangolin. Keep **Isolated Deployments** off, so Dokploy adds no network that
   joins the three services.
5. Deploy. Traefik starts once `pangolin-server` is healthy.

### 4. First Pangolin admin

Read the `SETUP TOKEN` in the `pangolin-server` logs (Dokploy's **Logs** tab,
or `docker logs <container> 2>&1 | grep -A1 "SETUP TOKEN"`), open
`https://pangolin.home.arpa:8443/auth/initial-setup`, enter the token, and
create the admin account and the first organization. Sign-up without an
invite is off: invite other users from the dashboard.

### 5. Local site and the Presence resource

1. **Sites**: add a site of type **Local** if none exists (the only type
   without gerbil).
2. **Resources > Add**: type HTTP, domain `home.arpa`, subdomain `presence`,
   site **Local**, target `http://presence:1010`.
3. Keep **Authentication (SSO) on**, allowed to your own user or role only.
   Never make it public: the app stores Steam credentials.

### 6. Open Presence

Open **https://presence.home.arpa:8443**, sign in to Pangolin, then to
Presence with the `ADMIN_KEY`. Every URL carries `:8443`; plain
`http://<name>:8880` redirects to it.

Add an account (username + password + game) and press Start. On the first
login approve the sign-in in the Steam mobile app, or edit the account with a
fresh Steam Guard code and start again. After the first login a refresh token
is stored in the `presence-data` volume: restarts need neither passwords nor
Steam Guard.

### Without Pangolin (development only)

Run `dotnet run` in `backend/` with `ADMIN_KEY` set and `npm run dev` in
`frontend/`, then open `http://localhost:1010`.

## Tests

```bash
cd backend/tests/Presence.Tests && dotnet test
```

Covers the parts that fail silently: the achievement schema parser (binary
KeyValues, unlock bits, progress counters), the behavior schedules (stability,
midnight spillover), the goal sanitizer, the bulk-import parser, the stats
store (deferred writes, monthly compaction) and the token expiry reader.

## Presence login (second lock)

Pangolin checks every request first; this login stays behind it.
`ADMIN_KEY` is required: at least 16 characters, e.g. the output of
`openssl rand -base64 32`. Without it, with a shorter one or with the
`.env.example` placeholder, the backend logs why and refuses to start, so the
container exits.

- **Login**: every page redirects to `/login` until the key is entered. The
  backend then issues a random 32-byte session token; the browser keeps only
  that token, in an `httpOnly`, `SameSite=Strict` cookie for 30 days (`Secure`
  when the request arrived over HTTPS, per `X-Forwarded-Proto`). The admin key
  itself is never stored in the browser.
- **Sessions**: `/data/sessions.json` holds only SHA-256 hashes of the tokens,
  each with a 30-day expiry, next to a hash of `ADMIN_KEY`. Every `/api` call
  carries the token and the backend checks it in constant time. Sign-out
  deletes the session; changing `ADMIN_KEY` signs every session out. Any `401`
  from the API sends the browser back to `/login`.
- **Failed logins**: 5 per minute per client address, and 50 per minute
  overall; past either, the login answers `429` until the minute is over.
  Existing sessions keep working. The client address is the last
  `X-Forwarded-For` entry, the one Pangolin's Traefik appends; with no
  `forwardedHeaders.trustedIPs` set, Traefik drops any `X-Forwarded-*` the
  client sent. `presence` publishes no port, so no client gets around it.
- **CSRF**: a POST / PUT / PATCH / DELETE through the frontend (`/api/*`,
  `/auth/login`, `/auth/logout`) needs an `Origin` (or `Referer` when `Origin`
  is missing) whose `host:port` equals the request's `Host`; otherwise `403`.
  No configuration. DNS rebinding is covered by the login: the attacker's origin
  never holds the cookie.
- **Backend**: listens on `127.0.0.1:1011` inside the container only, accepts
  only `localhost` and `127.0.0.1` as `Host`, answers `403` to any write carrying
  a browser `Origin` or a cross-site `Sec-Fetch-Site`, and `/api/restore` takes
  only `application/zip`.

## How it works

```
browser ──https :8443──> pangolin-traefik (TLS, Pangolin SSO) ──http://presence:1010──>
        Next.js (login, /api proxy route) ──127.0.0.1:1011──> .NET backend ──> Steam network (one client per account)
        └──────────────────── container presence ──────────────────────┘
```

The frontend proxies `/api/*` to the backend at request time (route handler,
not build-time rewrites), adding the session token from the cookie, so no CORS is
involved. `docker-entrypoint.sh` starts both processes; the container stops
when either one exits, and `docker stop` reaches both so the backend flushes
its stats.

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
(Dokploy's Environment tab, see `.env.example`) only configures the app and
Pangolin. `docker-compose.yml` passes `presence` its variables by name, so a
new one must be added to its `environment:` list.

| Variable | Default | Purpose |
|---|---|---|
| `ADMIN_KEY` | none, **required** | Login key, at least 16 characters (`openssl rand -base64 32`) |
| `PANGOLIN_SERVER_SECRET` | none, **required** | Signs Pangolin sessions (`openssl rand -base64 48`); never reaches `presence` |
| `PANGOLIN_HTTP_PORT` | `8880` | Host port of Traefik's HTTP-to-HTTPS redirect |
| `PANGOLIN_HTTPS_PORT` | `8443` | Host port of Traefik's HTTPS; keep `app.dashboard_url` in `pangolin/config.yml` in sync |
| `DISCORD_WEBHOOK_URL` | unset | Notification webhook (an account can override it) |
| `PRESENCE_SECRETS_KEY` | key generated once in `/data/secrets.key` | Encrypts stored secrets at rest |
| `AUTO_CLAIM_FREE_GAMES` | `false` | Initial value of the *Auto-add* checkbox |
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
  pages) through the same web session and farms the games with card drops
  remaining the way ArchiSteamFarm does by default: one game at a time, in
  badge-page order, since idling several at once drops almost nothing. Games
  under 3 h played (ASF's `HoursUntilCardDrops` for restricted accounts) first
  idle together, most played first, until one reaches 3 h. A custom title stays
  next to the farmed game. It re-checks every 20-30 min, moves to the next game
  when the current one reaches 0, and at 0 overall says so (event + Discord) and
  hands the announced set back to the configured games and their goals. While
  it farms, it decides the announced set; hour goals wait.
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
  stats, events, tokens — not artwork, sessions or the secrets key). Secrets
  are always stored encrypted (AES-256-GCM): with `PRESENCE_SECRETS_KEY`, or
  else with a key generated once into `/data/secrets.key` (mode 600), and
  plaintext records from older versions are encrypted on load. Restoring a
  backup elsewhere needs that key: copy `secrets.key` to the new volume, or
  set the same `PRESENCE_SECRETS_KEY`.
- Playtime is written to disk in a 30 s window instead of on every commit, and
  day buckets older than 90 days are folded into one bucket per month.
- No game process runs: no VAC risk (VAC only scans the real game process).
- One "in-game" session per account: launching a real game elsewhere overrides
  that account's presence (it comes back on reconnect).
- Steam playtime accumulates on every running account.
- Passwords are stored in the data volume to allow re-authentication; protect
  that volume, or clear the password from the UI once a token is stored.
