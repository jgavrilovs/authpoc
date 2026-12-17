# Portfolio Desk: session lab

A local learning lab about login sessions. It mimics a portal in the middle of a migration: an old server-rendered site (Legacy.Mvc) and a new React app (SPA) that share one login session.

This is Stage 1 of 6. It builds the skeleton: two logins, one shared cookie, and the session stored in Redis.

```
Browser ──► Legacy.Mvc  https://localhost:7443   logins, session renewal, legacy pages, SPA files
                │
                └─ /api/* ──► Portal.Api  http://localhost:7081   reads the session, never writes it

Redis: the session ticket   Postgres: companies, suggestions   Keycloak: the two logins
```

Only Legacy.Mvc is opened in the browser. It also serves the SPA at `/app/`.

## Prerequisites

.NET SDK 11, Node.js, Docker, and a trusted .NET dev certificate (run `dotnet dev-certs https --trust` once if the browser warns about https).

## Run it

Start Redis, Postgres and Keycloak, and wait until they are healthy:

```
docker compose up -d --wait
```

Build the SPA into Legacy.Mvc (once, and again after you change it):

```
npm --prefix src/spa ci && npm --prefix src/spa run build
```

Terminal 1, the API:

```
dotnet run --project src/Portal.Api
```

Terminal 2, the legacy site:

```
dotnet run --project src/Legacy.Mvc
```

Open https://localhost:7443.

| Account | Sign-in | Password |
| --- | --- | --- |
| `anna` | Staff | `dev-only-password` |
| `carl` | Customer | `dev-only-password` |

The services from `docker compose`, reachable from this machine only:

| Service | Address | Login |
| --- | --- | --- |
| Keycloak admin console | http://localhost:8080 | `admin` / `dev-only-password` |
| PostgreSQL | `127.0.0.1:5432` | database `portal`, user `portal` / `dev-only-password` |
| Redis | `127.0.0.1:6379` | no password |

All credentials in this repo are local, dev-only values.

## What to try in Stage 1

1. Sign in as `anna` (Staff). You land on the legacy Companies page: user, portfolio, mode, and a search box.
2. Open the Explorer link. It is the same page built in React. The session strip at the bottom shows the same session prefix on both sides.
3. Search on both sides. Search for `%` or `_` as well: they match literally.
4. Send a suggestion on the legacy page.
5. Watch "Renewed at" and "Expires at". The session lasts 30 minutes and renews only once half of that is gone. To see it sooner, start both apps with `Session__Lifetime=00:01:00` in front of `dotnet run`.
6. Log out. Both pages now need a sign-in. Then sign in as `carl` (Customer) and compare.

## Look at the session in Redis

```
docker compose exec redis redis-cli --scan --pattern 'auth:ticket:*'
```

There is one key per signed-in session. The cookie `portal.auth` holds only this key (encrypted). To read one session and its time to live, paste a key from the list:

```
docker compose exec redis redis-cli GET auth:ticket:PASTE_KEY_HERE
```

```
docker compose exec redis redis-cli TTL auth:ticket:PASTE_KEY_HERE
```

The value is the ticket: name, idp, portfolio, mode and times. It holds no access, refresh or ID token.

## Tests

```
dotnet test
```

The tests start their own Postgres and Redis containers, so Docker must be running.

## Known behaviour

- `docker compose down` removes everything, including the Data Protection keys that protect the cookie. Restart both apps after `docker compose up` again (until you do, sign-in fails), and sign in again.
- On the request that renews the session, the legacy page still shows the old times. The page is drawn from the ticket as it was read, before the renewal is written. The next request shows the new times.
- Keycloak asks you to confirm logout until Stage 4.

## Stages

1. Skeleton: logins, shared cookie, Redis ticket store, sliding expiration, pages. **(current)**
2. Reproduce: settings as ticket claims, and a failing lost-update test.
3. Fix settings: Postgres as truth, versioned Redis cache, immutable ticket.
4. Tokens: stored apart from the ticket, single refresh, one-time refresh tokens.
5. Stale tab guard: compare the rendered portfolio with the current one.
6. SPA hygiene: 401/403 handling, required CSRF header, `__Host-` cookie.

The design is in `docs/superpowers/specs/2026-12-17-session-poc-design.md`.
