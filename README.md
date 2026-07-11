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
| PUT | `/api/accounts/{username}` | Update password / guard code / app id / auto-start |
| DELETE | `/api/accounts/{username}` | Stop, delete account + its token |
| POST | `/api/accounts/{username}/start` | Start the worker |
| POST | `/api/accounts/{username}/stop` | Stop the worker |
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

- No game process runs: no VAC risk (VAC only scans the real game process).
- One "in-game" session per account: launching a real game elsewhere overrides
  that account's presence (it comes back on reconnect).
- Steam playtime accumulates on every running account.
- Passwords are stored in the data volume to allow re-authentication; protect
  that volume, or clear the password from the UI once a token is stored.
