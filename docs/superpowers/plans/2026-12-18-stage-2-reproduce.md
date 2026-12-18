# Stage 2: Reproduce the lost update

**Goal:** Portfolio and mode can be changed on the legacy page and in the SPA, stored the naive way (claims in the ticket, changed with `SignInAsync`). Tests against real Redis prove that a change can be lost, with a test-only gate and a controlled clock. The lost-update tests FAIL in this stage and are kept.

**Architecture:** Unchanged from Stage 1. Only Legacy.Mvc writes the session, so Legacy.Mvc owns every endpoint that changes a setting, including the two under `/api/me/settings/*` that the SPA calls. They are matched before the YARP catch-all route, so Portal.Api stays read-only.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`. Stage 2 notes: `docs/superpowers/specs/2026-12-17-later-stage-notes.md`.

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries. No new NuGet or npm packages.
- Check official docs or the `release/11.0` source for every framework behaviour you rely on; report anything you could not verify.
- Portal.Api never writes the session: no `SignInAsync`, no renewal, no ticket removal.
- Do not fix the race. No versioning, no Postgres settings table, no `IUserSettings`, no CSRF header, no stale-tab guard: those are Stages 3 to 6.
- No sleeps or retries to order requests in tests. A timeout that only fails a hung test is fine.
- Keep code small and readable; this is a learning lab. No handling of rare edge cases beyond what a task lists.
- No real secrets. Nothing is pushed. Commit on the current branch `stage-2-reproduce`.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.
- Tests need Docker (Testcontainers). Run them with `dotnet test` from the repo root.

---

### Task 1: Change portfolio and mode on the server

**Files:**
- Modify: `src/Legacy.Mvc/` (new settings code and endpoints, `Controllers/CompaniesController.cs`, `Program.cs` if needed), `src/Portal.Api/Controllers/MeController.cs`, `src/Shared/Catalog/OwnPortfolio.cs`
- Test: `tests/SessionPoc.Tests/` (new `SettingsTests.cs`; update `SharedSessionTests.Me_has_the_documented_shape`)

**Interfaces produced:**
- Legacy form posts, antiforgery checked as for `/suggestions`: `POST /settings/portfolio` (field `portfolioId`) and `POST /settings/mode` (field `mode`). Success redirects to `/companies`. A portfolio that is not the user's own, or an unknown mode, is 400 and changes nothing.
- SPA calls, handled by Legacy.Mvc: `PUT /api/me/settings/portfolio` with JSON `{ "portfolioId": 2 }` and `PUT /api/me/settings/mode` with JSON `{ "mode": "Advanced" }`. Success is 204. Invalid value is 400. Signed out is 401 with no `Location` header.
- `GET /api/me` gains `portfolios` (the user's own portfolios, `[{ id, name }]`, ordered by id) right after `portfolio`. Property order: `name, idp, portfolio, portfolios, mode, session`.
- The legacy page model `CompaniesPage` gains `IReadOnlyList<Portfolio> Portfolios`.

**Rules:**
- The change is deliberately naive: read the current user from the claims, replace one value, call `HttpContext.SignInAsync(SessionDefaults.Scheme, newPrincipal)` with no properties. Put it in one small class in Legacy.Mvc with `SetPortfolioAsync` and `SetModeAsync`, used by both the form and the JSON endpoints. Add a comment that it rewrites the whole ticket and restarts the session lifetime.
- Every change endpoint needs a signed-in user (`[Authorize]`): without a live session `SignInAsync` would create a new one. Do not use the `OwnPortfolio` policy on them: switching is the way out when the current portfolio is no longer the user's.
- The JSON endpoints have no antiforgery token (the SPA has none; the required header comes in Stage 6). Exempt them from the global antiforgery filter and say in a comment what protects them until then: the cookie is `SameSite=Lax`, so it is not sent on a cross-site `PUT`.
- Mode accepts only the names `Simple` and `Advanced`, not numbers.
- The `OwnPortfolio` handler already loads the user's portfolios; keep the list for the request instead of querying twice.

- [ ] **Step 1:** Write failing tests in `SettingsTests` (collection `Infra`, style of `LegacyTests` and `SharedSessionTests`):
  - `Form_changes_portfolio`, `Form_changes_mode`: post with the antiforgery token from `/companies`; redirect to `/companies`; the page then shows the new value; the session key is unchanged; the ticket in Redis has the new claim and the other setting is untouched.
  - `Api_changes_portfolio`, `Api_changes_mode`: 204; `GET /api/me` through the proxy (real Portal.Api on Kestrel, as in `SharedSessionTests`) then returns the new value.
  - `Portfolio_not_the_users_own_is_400` and `Unknown_mode_is_400` (also `"1"`), for form and API; the ticket in Redis is unchanged.
  - `Api_change_signed_out_is_401_with_no_redirect`; `Form_change_without_antiforgery_token_is_400`.
  - `Change_does_not_create_a_second_session`: one `auth:ticket:*` key for that session before and after.
  - `Me_lists_the_users_portfolios`: Retail and Automotive.
- [ ] **Step 2:** Run `dotnet test`; expect the new tests to FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `dotnet test`; expect all PASS.
- [ ] **Step 5:** Commit.

### Task 2: Portfolio and mode controls on both pages

**Files:**
- Modify: `src/Legacy.Mvc/Views/Companies/Index.cshtml`, `src/Legacy.Mvc/wwwroot/css/site.css`, `src/spa/src/App.tsx`, `src/spa/src/api.ts`
- Test: `tests/SessionPoc.Tests/LegacyTests.cs`

**Interfaces consumed:** everything produced by Task 1.

**Rules:**
- The two read-only pills become two controls in the same place, on both pages, looking the same: one for portfolio (every portfolio of the user), one for mode (Simple, Advanced). One click changes the value, the current value is clearly marked (`aria-pressed` or equivalent), and each control has an accessible name. They must work for several portfolios, not just two.
- Legacy: plain forms with buttons, no JavaScript, antiforgery token as in the suggestion form.
- SPA: `api.ts` gets `setPortfolio(id)` and `setMode(mode)` using `PUT`, with the same 401/403/other handling as `get`. After a successful change, run the current search again (it reloads `/api/me` too). Disable the controls while a change is in flight. A failed change shows the existing error notice.
- Styles go in `site.css` (the SPA imports it): calm, matches the existing page, light and dark, visible keyboard focus. Use the frontend-design skill.
- No stale-tab protection and no optimistic UI: the page shows what the server last said.

- [ ] **Step 1:** Write failing tests in `LegacyTests`: `Companies_page_has_portfolio_and_mode_controls` (a button per portfolio and per mode, the current ones marked, forms post to `/settings/portfolio` and `/settings/mode` with a token). Update existing tests that asserted the pills.
- [ ] **Step 2:** Implement the legacy view and the styles.
- [ ] **Step 3:** Implement the SPA; `npm --prefix src/spa run build` must succeed (it type-checks).
- [ ] **Step 4:** Run `dotnet test`; expect all PASS.
- [ ] **Step 5:** Commit.

### Task 3: The lost-update tests and the README

**Files:**
- Modify: `tests/SessionPoc.Tests/Support/LegacyFactory.cs`, `README.md`, `docs/superpowers/specs/2026-12-17-later-stage-notes.md`
- Create: `tests/SessionPoc.Tests/LostUpdateTests.cs`

**Interfaces consumed:** `PUT /api/me/settings/portfolio`, `PUT /api/me/settings/mode` from Task 1; `TestClock`; `LegacyFactory`.

**The gate (test project only, never in `src/`):** a startup filter in `LegacyFactory`, like `TestSignIn`, that adds middleware in front of the app's own pipeline. For a request carrying the header `X-Test-Gate` it calls `context.AuthenticateAsync()` (the cookie handler reads the ticket from Redis, decides about renewal, and caches the result for the request), signals the test that the request has read its ticket, and waits until the test releases it. Then the request continues normally. Use `TaskCompletionSource`, no sleeps. The factory exposes the gate so a test can await "request B has read the ticket" and then call "release". Confirm in the `release/11.0` source of `CookieAuthenticationHandler` that the read and the renewal decision are cached per request, and say where in a comment.

**Tests** in `LostUpdateTests` (collection `Infra`, all three carry `[Trait("Category", "Race")]`). Each asserts the correct behaviour and reads the result from the ticket stored in Redis:

1. `Portfolio_change_survives_a_renewal_that_started_before_it`. Sign in (portfolio 1). Advance the clock 16 minutes (past half of the 30-minute lifetime). Request B: `GET /companies` with the gate header; wait until it has read the ticket. Request A: change the portfolio to 2 and await its response; assert Redis now says 2. Release B and await its response. Assert Redis still says 2. **Must FAIL in this stage:** B's renewal writes portfolio 1 back.
2. `Portfolio_change_survives_a_mode_change_that_started_before_it`. No clock change. Request B: change mode to `Advanced` with the gate header; wait until it has read the ticket. Request A: change the portfolio to 2 and await it. Release B and await it. Assert Redis says portfolio 2 and mode `Advanced`. **Must FAIL in this stage:** B rewrites the whole ticket from what it read.
3. `Without_a_renewal_the_portfolio_change_survives`. Same as test 1 but the clock is not advanced. **Must PASS:** it shows the gate alone does not cause the loss.

The failure message of tests 1 and 2 should say what happened in plain words (for example "the renewal put portfolio 1 back").

- [ ] **Step 1:** Add the gate and write the three tests.
- [ ] **Step 2:** Run the race tests only. Find the right filter for this setup (`global.json` selects Microsoft.Testing.Platform; xunit.v3) and confirm it by running it. Expect: tests 1 and 2 FAIL with the lost-update message, test 3 PASSES. Run each failing test 5 times to confirm it fails the same way every time.
- [ ] **Step 3:** Run the whole suite; expect exactly those 2 failures and nothing else.
- [ ] **Step 4:** README: mark Stage 2 as current; "What to try in Stage 2" (switch portfolio and mode on both pages, see the claim change in Redis under the same key); a short section "The lost update" explaining both races in plain words with a small timeline; the exact commands to run only the race tests and to run everything except them; say clearly that 2 tests fail on purpose until Stage 3. Keep the README's existing tone.
- [ ] **Step 5:** In the later-stage notes, add under Stage 3 that both red tests must turn green on `Settings:Storage=Separate`, and under Stage 6 that the settings endpoints in Legacy.Mvc need the CSRF header too.
- [ ] **Step 6:** Commit.
