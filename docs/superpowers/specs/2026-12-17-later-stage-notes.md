# Notes for Stages 2 to 6

Findings from the Stage 1 final review that the later plans must account for.
"Tried" means it was run against real Redis; the rest comes from reading the
`release/11.0` source.

## Stage 2

- The race reproduces on the Stage 1 code without app changes (tried): past half-life a
  late renewal puts the old portfolio back; before half-life the change survives.
- Gate request B in a test-only startup filter: call `AuthenticateAsync()`, then wait. The
  handler caches that read for the request. An outer `OnStarting` callback is no use as a
  gate, because callbacks run last-registered first.
- `WithWebHostBuilder` loses `LegacyFactory`'s helpers; give it an optional services hook.
- Endpoints that change settings must be `[Authorize]`: without a live session `SignInAsync`
  creates a new one.
- Portfolio and mode changes both rewrite the whole ticket, so two at once can lose an update
  with no renewal involved.
- `SignInAsync` with new properties restarts the session lifetime. Decided in Stage 2: accepted, a
  change counts as activity.
- The kept red tests carry the trait `Category=Race` and run in the default `dotnet test`, so the
  suite is red by two until Stage 3. The README has the filter commands.

## Stage 3

- Done: portfolio and mode are read through `GetCurrentUser()` in several places. Split identity
  from settings before adding `IUserSettings`. (Task 1: `CurrentUser` is identity only.)
- Moved to Stage 5, done in Stage 5: the SPA calls `/api/companies`, then `/api/me`. A change in between labels one
  portfolio's companies with the other's name. Return the portfolio id with the results.
- Done: both red tests in `LostUpdateTests` (renewal, and mode change) are green on
  `Settings:Storage=Separate` and still red on `Ticket`.
- Found in Stage 3, done in Stage 3: settings survive logout, so a portfolio that is no longer the
  user's own gave a 403 that signing in again did not fix. The login now moves the settings to the
  first own portfolio (one statement, with a cache write). A switch on the 403 page is still open.

## Stage 4

- Done: the session key does not exist yet in `OnTokenValidated`. Keep the token response for the
  request and write it in the cookie's `OnSignedIn`, where the key is set (tried). (Task 1.)
- Done: delete tokens in `RedisTicketStore.RemoveAsync`; `SigningOut` is too late. (Task 1.)
- Done: renewing the ticket must extend the token key's lifetime as well. (Task 1.)
- Done: read the id token before signing out of `Cookies`, or `id_token_hint` will be empty. (Task 1.)
- Done: after `invalid_grant`, sign out and answer 401 without proxying. Signing out also stops that
  request's own renewal. (Task 2: `TokenRefreshTests.Invalid_grant_removes_the_session_and_answers_401`.)
- Found in Stage 4 (tried with `curl` against Keycloak 26.8): a second use of a refresh token gets
  `invalid_grant` and also ends the client's session in Keycloak, so the refresh token from the first
  use is rejected too.

## Stage 5

- Done: return the portfolio id with the search results (moved from Stage 3), so the SPA can label a list
  with the portfolio it really came from. `GET /api/companies` answers `{ portfolio, companies }`.

## Stage 6 (done)

- Done: .NET 11's automatic CSRF check covers only endpoints with antiforgery metadata. The proxy
  route has none, so `/api/*` needs the explicit header check. (One middleware in Legacy.Mvc, before
  routing, for every `/api/*` path.)
- Done: the settings endpoints in Legacy.Mvc (`PUT /api/me/settings/portfolio` and `/mode`) have no
  antiforgery token. They need the CSRF header too. (Covered by the same middleware.)

## Any stage

- A late renewal of an old session cannot revive its ticket, but it still sends its old cookie,
  which can replace a newer login's cookie. The user then looks signed out.
