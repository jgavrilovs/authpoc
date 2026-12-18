# Portfolio Desk: session lab

A local learning lab about login sessions. It mimics a portal in the middle of a migration: an old server-rendered site (Legacy.Mvc) and a new React app (SPA) that share one login session.

This is Stage 6 of 6, the last stage: the lab is complete. Stage 1 built the skeleton: two logins, one shared cookie, and the session stored in Redis. Stage 2 let the user change portfolio and mode, stored them the naive way (as claims in the session ticket), and showed with tests that a change can be lost. Stage 3 fixes that: portfolio and mode move out of the ticket into Postgres, with a versioned copy in Redis. The ticket is not written again after login (only the normal renewal still writes it). The Stage 2 way is still there, bug included, so you can compare the two. Stage 4 keeps the tokens from Keycloak in Redis, beside the session (never in the ticket or the cookie). Before Legacy.Mvc sends an `/api/*` call on to Portal.Api, it refreshes the access token if it is about to expire, and only one request per session refreshes at a time. Stage 5 guards against a stale tab: a search sends the portfolio its page shows, and the server checks that it is still the current one. Stage 6 makes the SPA and the API strict with each other: `/api/*` answers 401 or 403 and never a login page, every `/api/*` call must carry a CSRF header, the cookie gets the `__Host-` prefix, and the SPA loads its settings from the server on every start (see "SPA rules").

```
Browser ──► Legacy.Mvc  https://localhost:7443   logins, session renewal, legacy pages, SPA files
                │
                └─ /api/* ──► Portal.Api  http://localhost:7081   reads the session, never writes it

Redis: the session ticket, the tokens, the settings cache   Postgres: companies, suggestions, user settings   Keycloak: the two logins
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

## What to try in Stage 4

1. Sign in as `anna` (Staff). The session strip has one more item: "Token expires at". Keycloak gives an access token for 60 seconds.
2. Use the Explorer (`/app/`) for a minute or more. Its calls go through `/api/*`. When the token has less than 30 seconds left, the next call refreshes it, and "Token expires at" moves forward. (The legacy pages do not call `/api/*`, so they do not refresh the token. They only show the time.)
3. Look at the token key in Redis (see "Look at the tokens" below). It has the same time to live as the ticket. It goes away when you log out.
4. Log out. Keycloak no longer asks you to confirm.

## What to try in Stage 5

1. Sign in as `anna` (Staff). Open `/companies` in two tabs. Both show Retail.
2. In tab 1, switch the portfolio to Automotive.
3. In tab 2 (it still shows Retail), search for `vo`. The page shows a notice: "The portfolio was changed in another tab. You are now looking at Automotive." Volvo is listed, and the page now shows Automotive.
4. Do the same with the Explorer (`/app/`) in two tabs. The second tab shows the same notice, loads the current portfolio and runs the search again.
5. In the Explorer, open the browser's network tools. A search sends the header `X-Portfolio-Id`. A search from a stale tab answers 409 first, then the SPA searches again.
6. Send a suggestion from a stale tab. It is saved, with no notice: only searches are checked.

## What to try in Stage 6

1. Call the API without the CSRF header. The answer is 400 with `{"reason":"csrf_header_required"}`:

   ```
   curl -k -i https://localhost:7443/api/me
   ```

2. Call it again with the header. Now the answer is 401: you sent no cookie, so you are signed out. There is no `Location` header and no login page:

   ```
   curl -k -i -H "X-Portal-Csrf: 1" https://localhost:7443/api/me
   ```

3. Sign in as `anna` (Staff) and open the browser's developer tools (Application or Storage tab, Cookies). The cookie is `__Host-portal.auth`, with Secure, HttpOnly, SameSite `Lax`, path `/` and no domain. The server sends no Domain attribute. For such a cookie the developer tools show the host (`localhost`) in the Domain column.
4. Open the Explorer (`/app/`) and look at the network tools. Every `/api/*` call sends `X-Portal-Csrf: 1`. On every start the SPA loads `/api/me/settings` and `/api/me` before the first search. Local storage and session storage are empty.
5. In the Explorer, switch the portfolio and at once click Companies. The legacy page opens only after the switch has finished, and it shows the new portfolio.

## SPA rules

- **401 and 403, never a redirect.** A call to `/api/*` that is signed out answers 401. A call for a portfolio that is not yours answers 403. Neither has a `Location` header, so the SPA never gets a login page as its JSON. On 401 the SPA itself goes to the sign-in page. An unknown `/api/...` path answers 404 from the API, never the SPA's `index.html`.
- **The CSRF header.** Every `/api/*` request through Legacy.Mvc must carry the header `X-Portal-Csrf`. Without it the answer is 400, before the session is read and before the call goes to Portal.Api. This covers Legacy.Mvc's own settings endpoints, the proxied endpoints and unknown paths. Why it works: a form on another site cannot set a header. A script on another site can try, but a custom header makes the browser ask the server first (a CORS preflight). No CORS policy exists in this lab, so the browser never sends the request. (.NET 11 also has an automatic CSRF check, but it covers only endpoints with antiforgery metadata. The proxy route has none, so `/api/*` needs this header.) The SPA adds the header in one place, the `request` function in `src/spa/src/api.ts`.
- **The cookie prefix.** The cookie is `__Host-portal.auth`. A browser accepts a `__Host-` cookie only from an https page, with `Secure`, with path `/` and with no domain. So the cookie is sent only to this host, and no other host or path can set or replace it. Tests check these attributes on sign-in, on a renewal and on the cookie that logout deletes.
- **Settings on every start.** `GET /api/me/settings` answers `{ "portfolio": { "id", "name" }, "portfolios": [ ... ], "mode", "version" }`. `GET /api/me` answers only who you are and the session: `{ "name", "idp", "session" }`. The SPA reads both on every start and keeps no settings in the browser.
- **A switch finishes before you leave.** If you click Companies, Explorer, Log out or the brand link while a switch is still being saved, the SPA waits for the save to finish, then opens the link. So the next page never loads before the switch has landed.

## The refresh race

Keycloak now gives **one-time refresh tokens**. A refresh token works once. The answer has a new refresh token, and the old one is dead.

The SPA often sends several calls at the same time. Without care, this goes wrong when the access token is about to expire:

1. Requests A and B arrive at the same time. Both read the tokens from Redis. Both see the same refresh token, R0.
2. A sends R0 to Keycloak and gets new tokens with refresh token R1.
3. B sends R0 to Keycloak too. R0 was already used, so Keycloak answers `invalid_grant`.
4. Legacy.Mvc must treat `invalid_grant` as "the login has ended": it signs the user out. The user did nothing wrong, but is logged out.

In this lab Keycloak does even more (checked with `curl`, Keycloak 26.8): after the second use of R0 it also rejects R1, with "Session doesn't have required client". So step 4 would happen even if A's tokens were kept.

How Stage 4 removes the race (`src/Legacy.Mvc/Auth/TokenRefresher.cs`):

- **The lock.** A request that needs a refresh first takes a lock in Redis, `auth:tokens-lock:{sessionKey}`, with `SET NX` and a random value. Only one request of the session gets it. The lock expires by itself after 15 seconds, so a crashed request cannot block the session for long. The token request gives up after 10 seconds, so a live request normally finishes before its lock expires. To release the lock, a Lua script deletes it only if it still holds the request's own value.
- **The re-check.** With the lock, the request reads the tokens again. Another request may have refreshed while this one waited for the lock. Then the tokens are fresh, and it uses them without a refresh.
- **The waiters.** A request that does not get the lock waits a little (50 ms) and reads the tokens again. It stops when the tokens are fresh, or takes the lock when it is free, or gives up after 15 seconds and answers 502.

So the old refresh token is sent to Keycloak only once. `TokenRefreshTests.Parallel_requests_with_an_expiring_token_refresh_exactly_once` sends 20 calls at the same time with an expiring token: all answer 200, and the fake Keycloak sees exactly one refresh. Without the lock, the same test fails: the calls answer 401 and the session is gone.

What happens after a refresh:

- **Success.** The new tokens replace the old ones in Redis. The key keeps its time to live. If Keycloak sends no new refresh or ID token, the old one is kept. The call goes on to Portal.Api with `Authorization: Bearer` and the new access token. (Portal.Api ignores it; a real API behind the proxy would use it.)
- **`invalid_grant`.** The session ends: the ticket and the tokens leave Redis, the cookie is deleted, and the call answers 401. It does not reach Portal.Api.
- **Any other error** (Keycloak down, timeout). The call answers 502. The session stays, and the next call tries again. After a timeout this can still end the session: Keycloak may have used the old refresh token already, and then the next try gets `invalid_grant`.
- **Logout during a refresh.** The new tokens are written only if the token key still exists. A refresh cannot bring back the tokens of a session that has logged out.

## The stale tab

Users keep several tabs open. Without the guard, this goes wrong:

1. Tab A and tab B both show the portfolio Retail.
2. In tab A the user switches to Automotive.
3. In tab B the user searches. The server searches the current portfolio, Automotive. Tab B shows the Automotive companies under the heading "Retail". Nothing tells the user.

What the guard does (`src/Shared/Catalog/RenderedPortfolioGuard.cs`):

- **What it compares.** Every search sends the id of the portfolio its page shows. The legacy search form has a hidden field `portfolioId`. The SPA sends the header `X-Portfolio-Id`. The guard compares this id with the user's current portfolio. A search without an id (a first page load, a bookmark) is not checked. An id that is not a number counts as a change.
- **What happens on a change.** `GET /api/companies` answers 409 with `{ "reason": "portfolio_changed", "portfolio": { "id", "name" } }` and does not search. The SPA then shows a notice, reads `/api/me/settings` again and searches again. The legacy page answers 200: it shows the current portfolio, runs the same search and shows the notice.
- **One rule for both apps.** The same filter class runs on both search actions. It looks at the `[ApiController]` attribute to choose: an API answers 409, a legacy page gets the notice. The SPA has no copy of the rule. It only sends the id and reacts to 409.
- **The comparison and the query cannot disagree.** A request reads the settings only once (`IUserSettings.GetAsync()`). The guard and the search use that same read. If the portfolio changes while a search runs, the search still answers for the portfolio it checked, and the next search shows the notice. `StaleTabTests.Search_that_started_before_the_change_answers_for_the_portfolio_it_checked` holds a search at that point and checks this.
- **Only searches are checked.** A suggestion or a settings switch from a stale tab works as before. A suggestion does not depend on the portfolio, and a switch sets a new value anyway.
- **Results name their portfolio.** `GET /api/companies` now answers `{ "portfolio": { "id", "name" }, "companies": [ ... ] }`. The SPA labels the list with this portfolio, not with the one from `/api/me/settings`.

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

- **A page that is already open.** Another tab still shows the old portfolio until it loads again. If the user acts there, the server uses the current portfolio, not the one on the screen. Stage 5 adds a guard for searches (see "The stale tab").
- **The SPA's two calls.** The SPA asks for the companies, then for its settings. If a switch happens between the two calls, the list of one portfolio is shown with the name of the other. Done in Stage 5: the results carry their portfolio, and the SPA labels the list with it.
- **A crash between Postgres and Redis.** A switch updates Postgres, then writes Redis. If the app stops between the two, Redis keeps the old version until the key expires (`Settings:CacheTtl`, 10 minutes by default).
- **A portfolio that is no longer yours.** The settings survive logout. If the saved portfolio is taken away from the user, the pages answer 403. Signing in again fixes it: the login moves the settings to the first portfolio the user owns and raises the version. The 403 page still has no switch of its own.

## Look at the session in Redis

```
docker compose exec redis redis-cli --scan --pattern 'auth:ticket:*'
```

There is one key per signed-in session. The cookie `__Host-portal.auth` holds only this key (encrypted). To read one session and its time to live, paste a key from the list:

```
docker compose exec redis redis-cli GET auth:ticket:PASTE_KEY_HERE
```

```
docker compose exec redis redis-cli TTL auth:ticket:PASTE_KEY_HERE
```

The value is the ticket: user id, name, idp and times (with `Settings__Storage=Ticket` also portfolio and mode). It holds no access, refresh or ID token.

## Look at the tokens

The tokens of a session are in a Redis hash under the same key as the ticket, with the prefix `auth:tokens:`. The commands below show the field names, the length of each token and the time to live. They do not print the tokens themselves. Do not paste tokens into chats or tickets.

```
docker compose exec redis redis-cli --scan --pattern 'auth:tokens:*'
```

```
docker compose exec redis redis-cli HKEYS auth:tokens:PASTE_KEY_HERE
```

```
docker compose exec redis redis-cli HSTRLEN auth:tokens:PASTE_KEY_HERE refresh_token
```

```
docker compose exec redis redis-cli TTL auth:tokens:PASTE_KEY_HERE
```

```
docker compose exec redis redis-cli HGET auth:tokens:PASTE_KEY_HERE access_expires_at
```

The time to live is the same as the ticket's. `access_expires_at` is not secret; it is what the strip shows.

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

This filter selects only the lost-update tests. The refresh race is tested in `TokenRefreshTests` and the stale tab in `StaleTabTests`.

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
- Logout does not ask you to confirm any more. Legacy.Mvc sends the ID token to Keycloak as `id_token_hint`. A session without tokens (only the tests make one) still sends `client_id`, and Keycloak then asks.
- Since Stage 6 the cookie is `__Host-portal.auth`. A browser that still has the old `portal.auth` cookie is signed out: sign in again. The old cookie is ignored and expires by itself.
- A token refresh is not stopped when the browser cancels the call. Keycloak may already have used up the old refresh token, so the new one must still be stored.

## Stages

1. Skeleton: logins, shared cookie, Redis ticket store, sliding expiration, pages.
2. Reproduce: settings as ticket claims, and failing lost-update tests.
3. Fix settings: Postgres as truth, versioned Redis cache, immutable ticket.
4. Tokens: stored apart from the ticket, single refresh, one-time refresh tokens.
5. Stale tab guard: compare the rendered portfolio with the current one.
6. SPA hygiene: 401/403 handling, required CSRF header, `__Host-` cookie, settings loaded on every start. **(current, the last stage)**

The design is in `docs/superpowers/specs/2026-12-17-session-poc-design.md`.
