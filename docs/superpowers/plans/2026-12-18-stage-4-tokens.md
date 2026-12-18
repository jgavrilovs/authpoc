# Stage 4: Tokens

**Goal:** The access, refresh and id tokens from login are kept in Redis under `auth:tokens:{sessionKey}`, never in the ticket or the cookie. Before Legacy.Mvc proxies an `/api/*` request it makes sure the access token is fresh, and at most one request per session refreshes at a time. Keycloak hands out one-time refresh tokens and short access tokens. A test proves that many parallel requests with an expiring token cause exactly one refresh.

**Architecture:** Only Legacy.Mvc writes tokens (at login, on refresh) and removes them (with the session). The token key lives and dies with the ticket: same TTL, extended on renewal, deleted on removal. The refresh is a single-flight per session, guarded by a Redis lock. Portal.Api still authenticates by the cookie only; it may read when the access token expires, to show it, and nothing else.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`. Notes: `docs/superpowers/specs/2026-12-17-later-stage-notes.md` (Stage 4, and "Any stage").

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries (for example no Duende.BFF). No new NuGet or npm packages.
- Check official docs or source for every framework, YARP, Redis or Keycloak behaviour and setting you rely on; report anything you could not verify.
- Tokens are never put in the ticket or the cookie (`SaveTokens` stays `false`), never logged, never sent to the browser, never shown on a page. A page may show only when the access token expires.
- Portal.Api never writes the session or the tokens and never refreshes.
- Do not build Stages 5 and 6 (stale-tab guard, CSRF header, `__Host-` cookie).
- No sleeps or retries to order requests in tests. A timeout that only fails a hung test is fine. Production code may wait in a short delay loop for a lock.
- Keep code small and readable; this is a learning lab. No handling of rare edge cases beyond what a task lists.
- No real secrets. Nothing is pushed. Commit on the current branch `stage-4-tokens`.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.
- Tests need Docker (Testcontainers). Run them with `dotnet test` from the repo root; the whole suite must pass.

---

### Task 1: Keep the tokens beside the session

**Files:**
- Create: `src/Shared/Session/TokenStore.cs`
- Modify: `src/Shared/Session/RedisTicketStore.cs`, `SessionDefaults.cs`, `SessionInfo.cs`, `SessionServiceCollectionExtensions.cs`, `src/Legacy.Mvc/Auth/OidcLogins.cs`, `Controllers/AccountController.cs`, `Program.cs`, `Views/Shared/_SessionStrip.cshtml`, `src/Portal.Api/Controllers/MeController.cs`, `src/spa/src/App.tsx`, `src/spa/src/api.ts`, `infra/keycloak/staff-realm.json`, `infra/keycloak/customers-realm.json`
- Test: `tests/SessionPoc.Tests/Support/FakeIdp.cs`, `LegacyFactory.cs`, new `TokenTests.cs`

**Interfaces produced:**
- `record SessionTokens(string AccessToken, string? RefreshToken, string? IdToken, DateTimeOffset AccessExpiresAt)`.
- `TokenStore` (Redis key `auth:tokens:{sessionKey}`): `ReadAsync(sessionKey)`; `CreateAsync(sessionKey, tokens, ttl)`; `ReplaceAsync(sessionKey, tokens)`, which writes only if the key still exists and keeps its TTL; `ExtendAsync(sessionKey, ttl)`; `RemoveAsync(sessionKey)`. `SessionDefaults.TokenKeyPrefix = "auth:tokens:"`.
- `GET /api/me`: `session` gains `tokenExpiresAt` (null when the session has no tokens). Both session strips show it as "Token expires at".

**Rules:**
- Login: the OIDC handler has the token response in `OnTokenValidated`, but the session key does not exist yet. Keep the response for the request and write it in the cookie handler's `OnSignedIn`, where the ticket properties carry the key. `AccessExpiresAt` is the injected clock's now plus `expires_in`.
- `RedisTicketStore.RemoveAsync` also deletes the token key, so logout, an expired ticket and a second login all take the tokens with them. `RenewAsync` gives the token key the ticket's new TTL. Portal.Api's read-only store does neither.
- Logout: read the id token before signing out of `Cookies`, and send it as `id_token_hint`, so Keycloak no longer asks the user to confirm. Remove the `client_id` workaround only if the hint makes it unnecessary; check Keycloak's documentation.
- Keycloak, both realms: access token lifetime 60 seconds; refresh tokens are one-time (`revokeRefreshToken` on, `refreshTokenMaxReuse` 0). Check the realm JSON field names against the Keycloak 26 documentation or its exported realm format.
- A session created without tokens (the tests' `/_test/signin`) simply has no token key; nothing may fail because of that.
- `FakeIdp` returns a `refresh_token` at login.

- [ ] **Step 1:** Write failing tests in `TokenTests` (collection `Infra`): `Login_stores_tokens_under_the_session_key` (a real fake-IdP login; the key exists with the same TTL as the ticket, within a second); `Tokens_are_not_in_the_ticket_or_the_cookie` (neither the stored ticket bytes nor the cookie contain the access, refresh or id token text); `Logout_removes_the_tokens_and_sends_the_id_token_hint`; `Renewal_extends_the_token_key`; `Second_login_removes_the_first_sessions_tokens`; `Me_shows_when_the_token_expires`; `Session_without_tokens_still_works`.
- [ ] **Step 2:** Implement.
- [ ] **Step 3:** Run `dotnet test`; expect all PASS. `npm --prefix src/spa run build` must succeed.
- [ ] **Step 4:** Commit.

### Task 2: Refresh once per session before proxying

**Files:**
- Create: `src/Legacy.Mvc/Auth/TokenRefresher.cs`
- Modify: `src/Legacy.Mvc/Program.cs`, `README.md`, `docs/superpowers/specs/2026-12-17-later-stage-notes.md`, `docs/superpowers/specs/2026-12-17-session-poc-design.md` (the "Not yet verified" line)
- Test: `tests/SessionPoc.Tests/Support/FakeIdp.cs`, new `TokenRefreshTests.cs`

**Behaviour:**
- For every signed-in request that Legacy.Mvc is about to proxy to Portal.Api: if the session has tokens and the access token expires within `Tokens:RefreshSkew` (default 30 seconds, by the injected clock), refresh first. Then proxy, with the current access token as `Authorization: Bearer` on the proxied request (Portal.Api ignores it; a real downstream would use it).
- Single-flight per session:
  1. Take the lock `auth:tokens-lock:{sessionKey}` with `SET NX PX` and a random value. The lock lifetime is longer than the token endpoint's timeout.
  2. Lock taken: read the tokens again. If another request has refreshed meanwhile, use those. Otherwise call the token endpoint of the user's own OIDC scheme (`grant_type=refresh_token`, that scheme's client id, secret, backchannel and configuration), store the new tokens with `TokenStore.ReplaceAsync`, and release the lock with a compare-and-delete Lua script, so a request never deletes a lock that is no longer its own.
  3. Lock not taken: wait and read the tokens again until they are fresh, the lock is gone (then try to take it), or a timeout passes.
- The token endpoint answers `invalid_grant`: sign the session out (the ticket and tokens leave Redis) and answer 401 without proxying. Any other refresh failure: answer 502 without proxying and keep the session.
- Portal.Api and the proxy route stay anonymous in Legacy.Mvc as before; a signed-out request is proxied untouched and Portal.Api answers 401.

**Tests** in `TokenRefreshTests` (collection `Infra`). `FakeIdp` gets a refresh grant: it counts refresh calls, rotates the refresh token, and answers `invalid_grant` for a refresh token that was already used or on request.
- `Parallel_requests_with_an_expiring_token_refresh_exactly_once`: log in through the fake IdP, move the clock so the access token is inside the skew, send 20 requests to `/api/me` through the proxy at the same time (real Portal.Api on Kestrel). All answer 200, `FakeIdp` saw exactly 1 refresh, and the store holds the rotated refresh token. Before trusting it, disable the lock locally once and confirm the test fails; say so in the report.
- `Fresh_token_is_not_refreshed`; `Refresh_keeps_the_token_keys_ttl`.
- `Invalid_grant_removes_the_session_and_answers_401`: the ticket key and token key are gone, the response has no body from Portal.Api, and the next request is signed out.
- `Proxied_request_carries_the_current_access_token`: point the proxy at a small stub destination in the test that records the `Authorization` header.
- `Lock_is_released_only_by_its_owner`: the compare-and-delete script leaves a lock with another value alone.
- `Refresh_after_logout_does_not_bring_the_tokens_back` (`ReplaceAsync` on a removed key writes nothing).

- [ ] **Step 1:** Write the failing tests.
- [ ] **Step 2:** Implement.
- [ ] **Step 3:** Run `dotnet test`; expect all PASS.
- [ ] **Step 4:** Check against the real Keycloak (`docker compose up -d --wait --force-recreate keycloak` to load the changed realms): with `curl`, get tokens for the lab client in a way the realm allows, or read Keycloak's documentation, and establish what really happens when a refresh token is used twice with `revokeRefreshToken` on and `refreshTokenMaxReuse` 0. Write the finding into the design doc's "Not yet verified" section (replace the line) and the README. If you cannot verify it, say so there.
- [ ] **Step 5:** README: Stage 4 is current; "What to try in Stage 4" (watch "Token expires at" move after about a minute of use; look at the token key and its TTL in Redis without printing token values, for example `redis-cli TTL` and `HKEYS`/`STRLEN`); a short section "The refresh race" explaining in plain words what goes wrong when two requests refresh with a one-time refresh token, and why the lock, the re-check and the waiters remove it; update "Known behaviour" (logout no longer asks to confirm). In the later-stage notes mark the Stage 4 items done.
- [ ] **Step 6:** Commit.
