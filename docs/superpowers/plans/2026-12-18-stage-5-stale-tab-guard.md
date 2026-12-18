# Stage 5: Stale tab guard

**Goal:** A tab that still shows an old portfolio cannot search as if nothing happened. Every search carries the portfolio id the page was rendered with. One shared filter compares it with the user's current portfolio: on a mismatch the API answers 409 with a reason code, and the legacy page renders again with a notice. Forms that are not a search are not checked.

**Architecture:** One filter in Shared, used by `GET /companies` in Legacy.Mvc and `GET /api/companies` in Portal.Api. It takes the current portfolio from `IUserSettings.GetAsync()`, which loads once per request, so the value it compares is the same one the query uses.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`. Notes: `docs/superpowers/specs/2026-12-17-later-stage-notes.md`.

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries. No new NuGet or npm packages.
- Check official docs or source for every framework behaviour you rely on; report anything you could not verify.
- Portal.Api never writes the session, the tokens or the settings.
- One filter class does the comparison for both apps. No second copy of the rule anywhere, the SPA included: the SPA only sends what it rendered and reacts to 409.
- Do not build Stage 6 (CSRF header, `__Host-` cookie, `GET /api/me/settings`).
- No sleeps or retries to order requests in tests. A timeout that only fails a hung test is fine.
- Keep code small and readable; this is a learning lab. No handling of rare edge cases beyond what the task lists.
- No real secrets. Nothing is pushed. Commit on the current branch `stage-5-stale-tab-guard`.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.
- Tests need Docker (Testcontainers). Run them with `dotnet test` from the repo root; the whole suite must pass.

---

### Task 1: The guard on both sides

**Files:**
- Create: `src/Shared/Catalog/RenderedPortfolioGuard.cs` (the filter)
- Modify: `src/Portal.Api/Controllers/CompaniesController.cs`, `src/Legacy.Mvc/Controllers/CompaniesController.cs`, `src/Legacy.Mvc/Views/Companies/Index.cshtml`, `src/spa/src/App.tsx`, `src/spa/src/api.ts`, `README.md`, `docs/superpowers/specs/2026-12-17-later-stage-notes.md`
- Test: `tests/SessionPoc.Tests/` (new `StaleTabTests.cs`; existing tests of `/api/companies`)

**Interfaces produced:**
- The rendered portfolio id travels as the header `X-Portfolio-Id` (SPA) or as the field `portfolioId` (legacy: a hidden field in the search form, which is a GET form, so it arrives in the query string).
- A request with no rendered id is not checked (a first page load, a bookmark).
- `GET /api/companies?q=` now answers `{ "portfolio": { "id", "name" }, "companies": [ ... ] }`, so results are always labelled with the portfolio they came from.
- Mismatch on the API: 409 with `{ "reason": "portfolio_changed", "portfolio": { "id", "name" } }`, where `portfolio` is the current one. No search runs.
- Mismatch on the legacy page: 200, the page for the current portfolio with the same search text applied, and a notice: "The portfolio was changed in another tab. You are now looking at {name}." The page's hidden field then carries the current id.
- A rendered id that is not a number counts as a mismatch.

**Rules:**
- The filter is an MVC filter applied by attribute to the two search actions only. For an API controller it short-circuits with the 409. For the legacy controller it records the mismatch for the request and lets the action run; the action reads that and adds the notice. Find a clean way for one class to do both, and say in a comment how it tells the two apart.
- The filter and the search query must use the same per-request read of the settings. Do not read the settings a second time anywhere in the request.
- `POST /suggestions` and the settings changes are not checked, by design. Do not add the hidden field to those forms.
- SPA: read `/api/me` before the first search, so the first search already sends the header. Every search sends the id of the portfolio the page currently shows. On 409 with `portfolio_changed`: show the same notice text as the legacy page, load `/api/me` again and run the search again for the new portfolio. Results are labelled from the search response's own `portfolio`.
- The test gate (`RequestGate` in `tests/SessionPoc.Tests/Support/LegacyFactory.cs`) already holds a request after it has authenticated and read its settings. It lives in `LegacyFactory`, so hold the request at Legacy.Mvc: a legacy search, or an API search going through the proxy if the gate can serve that.

**Tests** in `StaleTabTests` (collection `Infra`, `Separate` storage):
- `Api_search_with_the_current_portfolio_id_answers` (200, the response names portfolio 1) and `Api_search_without_an_id_is_not_checked`.
- `Api_search_from_a_stale_tab_is_409`: sign in with portfolio 1, change to 2, search with `X-Portfolio-Id: 1`. 409, reason `portfolio_changed`, portfolio 2 in the body, no companies.
- `Legacy_search_from_a_stale_tab_shows_the_notice`: `GET /companies?q=vo&portfolioId=1` after changing to 2. 200, the notice, Volvo listed, the hidden field says 2.
- `Legacy_search_with_the_current_id_has_no_notice`; `Search_with_a_non_numeric_id_is_a_mismatch` (API and legacy).
- `Suggestion_from_a_stale_tab_is_saved`: a suggestion posted after the portfolio changed elsewhere is stored and no notice is shown for it.
- `Search_that_started_before_the_change_answers_for_the_portfolio_it_checked`: hold a legacy search (`GET /companies?q=&portfolioId=1`) with the gate after it has read its settings; change the portfolio to 2 and await it; release. The held search answers 200 with no notice and only portfolio 1 companies: the id it compared is the id it queried. The next search with id 1 shows the notice.
- Update the existing tests that read `/api/companies` as a bare array.

- [ ] **Step 1:** Write the failing tests.
- [ ] **Step 2:** Implement the filter, both controllers and the legacy view.
- [ ] **Step 3:** Implement the SPA; `npm --prefix src/spa run build` must succeed.
- [ ] **Step 4:** Run `dotnet test`; expect all PASS.
- [ ] **Step 5:** README: Stage 5 is current; "What to try in Stage 5" (two tabs: switch the portfolio in one, search in the other, on both pages); a short section "The stale tab" in plain words: what goes wrong without the guard, what the guard compares, why the comparison and the query cannot disagree, and that non-search forms are not checked. In the later-stage notes mark the moved Stage 3 item (portfolio id with results) done.
- [ ] **Step 6:** Commit.
