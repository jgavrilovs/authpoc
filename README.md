# Portfolio Desk: session lab

A local learning lab about login sessions. It mimics a portal in the middle of a migration: an old server-rendered site (Legacy.Mvc) and a new React app (SPA) that share one login session.

This is Stage 3 of 6. Stage 1 built the skeleton: two logins, one shared cookie, and the session stored in Redis. Stage 2 let the user change portfolio and mode, stored them the naive way (as claims in the session ticket), and showed with tests that a change can be lost. Stage 3 fixes that: portfolio and mode move out of the ticket into Postgres, with a versioned copy in Redis. The ticket is not written again after login (only the normal renewal still writes it). The Stage 2 way is still there, bug included, so you can compare the two.

```
Browser ──► Legacy.Mvc  https://localhost:7443   logins, session renewal, legacy pages, SPA files
                │
                └─ /api/* ──► Portal.Api  http://localhost:7081   reads the session, never writes it

Redis: the session ticket, the settings cache   Postgres: companies, suggestions, user settings   Keycloak: the two logins
```

Only Legacy.Mvc is opened in the browser. It also serves the SPA at `/app/`.

## Prerequisites

.NET SDK 11, Node.js, Docker, and a trusted .NET dev certificate (run `dotnet dev-certs https --trust` once if the browser warns about https).

## Run it

Start Redis, Postgres and Keycloak, and wait until they are healthy:

```
docker compose up -d --wait
```

Postgres creates its tables only when its container is created. Stage 3 adds the table `user_settings`. If your containers were started before Stage 3, recreate them first (this also signs everybody out). `docker compose up --force-recreate` alone is not enough, because the Postgres data volume is kept. Use both commands:

```
docker compose down
docker compose up -d --wait
```

Restart both apps afterwards. The Data Protection keys are lost with `down`.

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

### Settings storage

`Settings:Storage` chooses where portfolio and mode are kept:

| Value | Where | Lost update |
| --- | --- | --- |
| `Separate` (default) | Postgres table `user_settings`, with a copy in Redis | fixed |
| `Ticket` | claims in the session ticket, the Stage 2 way | still there |

To run the Stage 2 way, start **both** apps with the same value. Terminal 1:

```
Settings__Storage=Ticket dotnet run --project src/Portal.Api
```

Terminal 2:

```
Settings__Storage=Ticket dotnet run --project src/Legacy.Mvc
```

The two apps must use the same storage. After you change the storage, log out and sign in again: a session started with one storage may have no settings in the other, and then every page answers 403.

`Settings:CacheTtl` is how long Redis keeps the settings copy (default `00:10:00`).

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

Since Stage 3 this is true only with `Settings__Storage=Ticket` (see "Settings storage" above).

## What to try in Stage 3

1. Sign in as `anna` (Staff). The session strip now has one more item: "Settings version". It starts at 1.
2. Switch the portfolio or the mode, on the legacy page or in the Explorer. The settings version goes up by one for every switch. "Renewed at" and "Expires at" do not move: a switch does not write the ticket any more.
3. Look at the ticket in Redis (see below) before and after a switch. The value is the same. It has no `portfolio_id` and no `mode` claim.
4. Look at the settings row and the Redis copy (see "Look at the settings" below). Both show the same version.
5. Log out and sign in again. You get back the portfolio and mode you chose. (In Stage 2 a login always started on the first portfolio, Simple.)
6. Run both apps with `Settings__Storage=Ticket` and sign in again. The strip has no settings version, and the Stage 2 behaviour is back.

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

The tests in `tests/SessionPoc.Tests/LostUpdateTests.cs` force this order. They do not depend on timing. A test-only gate in `LegacyFactory` holds request B right after it has read the ticket. The test runs request A to the end, then lets B go on. A test clock moves the time past half of the session lifetime. On `Ticket` storage the tests check the ticket in Redis. On `Separate` storage they check the row in Postgres, and that the copy in Redis says the same.

| Test | `Ticket` storage (Stage 2) | `Separate` storage (Stage 3) |
| --- | --- | --- |
| `Portfolio_change_survives_a_renewal_that_started_before_it` | **fails**: the renewal puts portfolio 1 back | passes |
| `Portfolio_change_survives_a_mode_change_that_started_before_it` | **fails**: the mode switch puts portfolio 1 back | passes |
| `Without_a_renewal_the_portfolio_change_survives` | passes: the gate alone does not lose anything | passes |
| `On_separate_storage_the_renewal_race_leaves_the_ticket_as_login_wrote_it` | skipped | passes |

The first two tests check the correct behaviour. They fail on `Ticket` storage and pass on `Separate`. The test file takes the storage from the environment variable `Settings__Storage` (default `Separate`), so you can run them both ways (see "Tests" below).

### How Stage 3 removes the race

With `Separate` storage:

- **The ticket is not rewritten.** A switch does not call `SignInAsync`. The ticket holds only who the user is (`sub`, `name`, `idp`). A late renewal still writes its old copy of the ticket, but that copy is the same as the new one, apart from the times. So the renewal race has nothing to lose.
- **Each switch changes one column and raises the version.** A portfolio switch runs `update user_settings set portfolio_id = ..., version = version + 1`. A mode switch changes only `mode`. Postgres runs the two updates one after the other, and each update starts from the current row, not from a copy read earlier. So a mode switch cannot put the old portfolio back.
- **The cache accepts only a higher version.** Redis keeps a copy of the row in the hash `user-settings:{userId}`. One Lua script is the only code that writes it. The script writes the full row only when the key is missing or the new version is higher than the one in Redis. A slow reader that read version 2 from Postgres cannot replace version 3 in Redis.

A request reads the settings once, when it first needs them. It reads Redis first. If the key is missing, it reads Postgres and offers that row to the cache through the same script. Portal.Api only reads; all switches go through Legacy.Mvc.

`On_separate_storage_the_renewal_race_leaves_the_ticket_as_login_wrote_it` checks the first point: after the race, the ticket is byte for byte what login wrote, apart from the renewal's new times.

The race tests hold request B after it read its ticket and its settings. `Portfolio_change_survives_a_mode_change_that_started_before_it` therefore shows that B, which holds the old settings, changes only its own column and leaves the new portfolio alone. The cache rule (the third point) is checked by `SettingsCacheTests`.

### What the fix does not cover

- **A page that is already open.** Another tab still shows the old portfolio until it loads again. If the user acts there, the server uses the current portfolio, not the one on the screen. Stage 5 adds a guard for this.
- **The SPA's two calls.** The SPA asks for the companies, then for `/api/me`. If a switch happens between the two calls, the list of one portfolio is shown with the name of the other. Stage 5 returns the portfolio id with the results.
- **A crash between Postgres and Redis.** A switch updates Postgres, then writes Redis. If the app stops between the two, Redis keeps the old version until the key expires (`Settings:CacheTtl`, 10 minutes by default).
- **A portfolio that is no longer yours.** The settings survive logout. If the saved portfolio is taken away from the user, the pages answer 403. Signing in again fixes it: the login moves the settings to the first portfolio the user owns and raises the version. The 403 page still has no switch of its own.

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

The value is the ticket: user id, name, idp and times (with `Settings__Storage=Ticket` also portfolio and mode). It holds no access, refresh or ID token.

## Look at the settings

The settings row in Postgres, the truth:

```
docker compose exec postgres psql -U portal -d portal -c "select * from user_settings"
```

The copy in Redis, and its time to live in seconds (`-2` means there is no copy now; the next request makes one):

```
docker compose exec redis redis-cli HGETALL user-settings:staff:anna
```

```
docker compose exec redis redis-cli TTL user-settings:staff:anna
```

For the customer, use `user-settings:customers:carl`. The version in Redis is never higher than the one in Postgres.

## Tests

```
dotnet test
```

The tests start their own Postgres and Redis containers, so Docker must be running.

All tests pass. They use `Separate` storage, unless a test says otherwise.

Only the race tests:

```
dotnet test --filter-trait "Category=Race"
```

The race tests on `Ticket` storage, the Stage 2 way. **2 tests fail on purpose** (the two lost-update tests above), and the Separate-only test is skipped:

```
Settings__Storage=Ticket dotnet test --filter-trait "Category=Race"
```

Everything except the race tests:

```
dotnet test --filter-not-trait "Category=Race"
```

## Known behaviour

- `docker compose down` removes everything, including the Data Protection keys that protect the cookie. Restart both apps after `docker compose up` again (until you do, sign-in fails), and sign in again.
- On the request that renews the session, the legacy page still shows the old times. The page is drawn from the ticket as it was read, before the renewal is written. The next request shows the new times.
- Keycloak asks you to confirm logout until Stage 4.

## Stages

1. Skeleton: logins, shared cookie, Redis ticket store, sliding expiration, pages.
2. Reproduce: settings as ticket claims, and failing lost-update tests.
3. Fix settings: Postgres as truth, versioned Redis cache, immutable ticket. **(current)**
4. Tokens: stored apart from the ticket, single refresh, one-time refresh tokens.
5. Stale tab guard: compare the rendered portfolio with the current one.
6. SPA hygiene: 401/403 handling, required CSRF header, `__Host-` cookie.

The design is in `docs/superpowers/specs/2026-12-17-session-poc-design.md`.
