import { type FormEvent, useCallback, useEffect, useRef, useState } from "react";
import { ApiError, type CompanySearch, type Me, getMe, searchCompanies, setMode, setPortfolio } from "./api";

type Results = { query: string } & CompanySearch;

const utcTime = (iso: string) => new Date(iso).toISOString().slice(11, 19) + " UTC";

type Failure = { error: ApiError; query: string };

function Notice({ error, onRetry }: { error: ApiError; onRetry: () => void }) {
  if (error.kind === "forbidden")
    return (
      <p className="notice" data-tone="error" role="alert">
        This portfolio is no longer yours, so its companies cannot be shown. <a href="/logout">Log out</a> and sign in again.
      </p>
    );
  return (
    <p className="notice" data-tone="error" role="alert">
      Something went wrong. <button className="button" data-variant="quiet" onClick={onRetry}>Try again</button>
    </p>
  );
}

export function App() {
  const [me, setMe] = useState<Me | null>(null);
  const [results, setResults] = useState<Results | null>(null);
  const [error, setError] = useState<Failure | null>(null);
  /** The portfolio name, when another tab changed the portfolio and the last search moved to it. */
  const [changed, setChanged] = useState<string | null>(null);
  const [text, setText] = useState("");
  const [changing, setChanging] = useState(false);
  const latest = useRef(0);

  // Each run gets a number; a response that is no longer the latest run is dropped.
  // shown: the portfolio the page shows. Without it (first load, after this page's own change) /api/me is read first.
  const run = useCallback(async (q: string, shown?: number) => {
    const id = ++latest.current;
    try {
      const portfolioId = shown ?? (await getMe()).portfolio.id;
      if (id !== latest.current) return;
      let found: CompanySearch;
      let changed = false;
      try {
        found = await searchCompanies(q, portfolioId);
      } catch (e) {
        if (!(e instanceof ApiError && e.kind === "portfolio_changed")) throw e;
        // Another tab changed the portfolio. Read the current one and search again for it.
        changed = true;
        const fresh = await getMe();
        if (id !== latest.current) return;
        found = await searchCompanies(q, fresh.portfolio.id);
      }
      if (id !== latest.current) return;
      // Fetched after the search has answered, not in parallel: only then does /api/me see the renewal the search caused.
      const current = await getMe();
      if (id !== latest.current) return;
      setMe(current);
      setResults({ query: q, ...found });
      setChanged(changed ? found.portfolio.name : null);
      setError(null);
    } catch (e) {
      if (id !== latest.current) return;
      setError({ error: e instanceof ApiError ? e : new ApiError("failed"), query: q });
    }
  }, []);

  useEffect(() => { void run(""); }, [run]);

  const search = (q: string) => { setText(q); void run(q, me?.portfolio.id); };
  // Send the change, then run the current search again. With no portfolio given, the run reads /api/me first, so this
  // page's own change is not taken for a change in another tab.
  const change = async (send: () => Promise<void>) => {
    const q = results?.query ?? "";
    setChanging(true);
    try {
      await send();
    } catch (e) {
      setError({ error: e instanceof ApiError ? e : new ApiError("failed"), query: q });
      setChanging(false);
      return;
    }
    setChanging(false);
    void run(q);
  };
  const submit = (e: FormEvent) => { e.preventDefault(); search(text); };

  const searched = results !== null && results.query !== "";
  // Label results with the portfolio the search answered for, not with what /api/me says.
  const portfolio = results?.portfolio.name;

  return (
    <>
      <header className="topbar">
        <a className="brand" href="/">Portfolio Desk</a>
        <span className="badge">SPA</span>
        {me && (
          <>
            <nav className="topbar-nav" aria-label="Main">
              <a href="/companies">Companies</a>
              <a href="/app/" aria-current="page">Explorer</a>
            </nav>
            <div className="topbar-user">
              <span>{me.name} <span className="muted">{me.idp === "staff" ? "staff" : "customer"}</span></span>
              <a className="button" data-variant="quiet" href="/logout">Log out</a>
            </div>
          </>
        )}
      </header>

      <main className="page">
        {me && (
          <>
            <div className="page-head">
              <h1>Companies</h1>
              <div className="controls">
                <div className="switch">
                  <span className="switch-label muted" id="portfolio-label">Portfolio</span>
                  <div className="switch-options" role="group" aria-labelledby="portfolio-label">
                    {me.portfolios.map((p) => (
                      <button key={p.id} type="button" aria-pressed={p.id === me.portfolio.id} disabled={changing}
                        onClick={() => void change(() => setPortfolio(p.id))}>{p.name}</button>
                    ))}
                  </div>
                </div>
                <div className="switch">
                  <span className="switch-label muted" id="mode-label">Mode</span>
                  <div className="switch-options" role="group" aria-labelledby="mode-label">
                    {["Simple", "Advanced"].map((m) => (
                      <button key={m} type="button" aria-pressed={m === me.mode} disabled={changing}
                        onClick={() => void change(() => setMode(m))}>{m}</button>
                    ))}
                  </div>
                </div>
              </div>
            </div>

            <form className="search" onSubmit={submit} role="search">
              <label htmlFor="q">Search by name</label>
              <input id="q" name="q" type="search" value={text} onChange={(e) => setText(e.target.value)} autoComplete="off" />
              <button className="button">Search</button>
            </form>
          </>
        )}

        {changed && !error && (
          <p className="notice" role="status">The portfolio was changed in another tab. You are now looking at {changed}.</p>
        )}

        {error && <Notice error={error.error} onRetry={() => void run(error.query, me?.portfolio.id)} />}

        {!error && results && me && (results.companies.length === 0 ? (
          <p className="notice">
            No company in {portfolio} has “{results.query}” in its name.{" "}
            <a href="/app/" onClick={(e) => { e.preventDefault(); search(""); }}>Show all</a>
          </p>
        ) : (
          <table className="results">
            <caption>
              {results.companies.length} {results.companies.length === 1 ? "company" : "companies"}{" "}
              {searched ? `matching “${results.query}”` : `in ${portfolio}`}
              {searched && (
                <a href="/app/" onClick={(e) => { e.preventDefault(); search(""); }}>Show all</a>
              )}
            </caption>
            <thead>
              <tr><th scope="col">Name</th><th scope="col">Sector</th><th scope="col">Country</th></tr>
            </thead>
            <tbody>
              {results.companies.map((c) => (
                <tr key={c.id}><td>{c.name}</td><td>{c.sector}</td><td>{c.country}</td></tr>
              ))}
            </tbody>
          </table>
        ))}
      </main>

      {me && (
        <footer className="session-strip" aria-label="Session">
          <p className="session-strip-key">Session <code>{me.session.keyPrefix}…</code></p>
          <dl>
            <div>
              <dt>Renewed at</dt>
              <dd><time dateTime={me.session.renewedAt}>{utcTime(me.session.renewedAt)}</time></dd>
            </div>
            <div>
              <dt>Expires at</dt>
              <dd><time dateTime={me.session.expiresAt}>{utcTime(me.session.expiresAt)}</time></dd>
            </div>
            {me.session.tokenExpiresAt && (
              <div>
                <dt>Token expires at</dt>
                <dd><time dateTime={me.session.tokenExpiresAt}>{utcTime(me.session.tokenExpiresAt)}</time></dd>
              </div>
            )}
            {me.settingsVersion > 0 && (
              <div>
                <dt>Settings version</dt>
                <dd>{me.settingsVersion}</dd>
              </div>
            )}
          </dl>
        </footer>
      )}
    </>
  );
}
