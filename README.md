# Portfolio Desk: session lab

A local learning lab about login sessions. It mimics a portal in the middle of a migration: an old server-rendered site (Legacy.Mvc) and a new React app (SPA) that share one login session.

This is Stage 2 of 6. Stage 1 built the skeleton: two logins, one shared cookie, and the session stored in Redis. Stage 2 lets the user change portfolio and mode, stores them the naive way (as claims in the session ticket), and shows with tests that a change can be lost.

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

## What to try in Stage 2

1. Sign in as `anna` (Staff). The Companies page has two switches: Portfolio (Retail, Automotive) and Mode (Simple, Advanced).
2. Switch the portfolio on the legacy page. The list now shows the companies of the new portfolio.
3. Open the Explorer link. It shows the same portfolio and mode. Switch them there, then go back to the legacy page: it shows the new values too.
4. Watch the session strip. The session prefix does not change, but "Renewed at" and "Expires at" move: every switch writes the ticket again and starts the 30 minutes again.
5. Look at the ticket in Redis (see below) before and after a switch. It is the same key. In the value, the `portfolio_id` or `mode` claim has changed, and so have the issued and expires times.

Each switch reads the user from the ticket, changes one value and writes the whole ticket back under the same key. The next section shows why this is a problem.

## The lost update

Two requests of one session can overlap: two tabs, or the SPA and a legacy page at the same time. Each request reads the ticket from Redis once, at the start. A request that writes the ticket later writes the copy it read. It does not read again. So a request that started before a change can write the old values back.

There are two ways this happens.

**A renewal.** After half of the 30 minutes the session renews on the next request. The cookie handler keeps a copy of the ticket it read and writes that copy when the response starts.

```
time   request B: GET /companies              request A: switch portfolio 1 → 2      Redis
 1     reads ticket (portfolio 1),                                                    portfolio 1
       decides to renew, keeps a copy
 2                                            reads ticket, writes portfolio 2        portfolio 2
 3     response starts: renewal writes                                                portfolio 1  (lost)
       its copy (portfolio 1)
```

**Two switches.** A mode switch also writes the whole ticket from the copy it read. No renewal is needed for this one.

```
time   request B: switch mode to Advanced     request A: switch portfolio 1 → 2      Redis
 1     reads ticket (portfolio 1, Simple)                                             portfolio 1, Simple
 2                                            reads ticket, writes portfolio 2        portfolio 2, Simple
 3     writes portfolio 1, Advanced                                                   portfolio 1, Advanced  (lost)
```

The user sees the portfolio jump back, with no error.

The tests in `tests/SessionPoc.Tests/LostUpdateTests.cs` force this order. They do not depend on timing. A test-only gate in `LegacyFactory` holds request B right after it has read the ticket. The test runs request A to the end, then lets B go on. A test clock moves the time past half of the session lifetime. The tests check the result in Redis.

| Test | Expected in Stage 2 |
| --- | --- |
| `Portfolio_change_survives_a_renewal_that_started_before_it` | **fails**: the renewal puts portfolio 1 back |
| `Portfolio_change_survives_a_mode_change_that_started_before_it` | **fails**: the mode switch puts portfolio 1 back |
| `Without_a_renewal_the_portfolio_change_survives` | passes: the gate alone does not lose anything |

The first two tests check the correct behaviour, so they fail on purpose until Stage 3 fixes the race.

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

In Stage 2, **2 tests fail on purpose**: the two lost-update tests above. Every other test passes. They stay red until Stage 3.

Only the race tests:

```
dotnet test --filter-trait "Category=Race"
```

Everything except the race tests (all green):

```
dotnet test --filter-not-trait "Category=Race"
```

## Known behaviour

- `docker compose down` removes everything, including the Data Protection keys that protect the cookie. Restart both apps after `docker compose up` again (until you do, sign-in fails), and sign in again.
- On the request that renews the session, the legacy page still shows the old times. The page is drawn from the ticket as it was read, before the renewal is written. The next request shows the new times.
- Keycloak asks you to confirm logout until Stage 4.

## Stages

1. Skeleton: logins, shared cookie, Redis ticket store, sliding expiration, pages.
2. Reproduce: settings as ticket claims, and failing lost-update tests. **(current)**
3. Fix settings: Postgres as truth, versioned Redis cache, immutable ticket.
4. Tokens: stored apart from the ticket, single refresh, one-time refresh tokens.
5. Stale tab guard: compare the rendered portfolio with the current one.
6. SPA hygiene: 401/403 handling, required CSRF header, `__Host-` cookie.

The design is in `docs/superpowers/specs/2026-12-17-session-poc-design.md`.
