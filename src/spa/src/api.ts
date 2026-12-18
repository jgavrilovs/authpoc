export type Me = {
  name: string;
  idp: string;
  portfolio: { id: number; name: string };
  portfolios: { id: number; name: string }[];
  mode: string;
  /** 0 in Ticket storage, where settings have no version. */
  settingsVersion: number;
  /** tokenExpiresAt: when the access token expires; null for a session without tokens. */
  session: { keyPrefix: string; renewedAt: string; expiresAt: string; tokenExpiresAt: string | null };
};

export type Company = { id: number; name: string; sector: string; country: string };

/** The results and the portfolio they came from. */
export type CompanySearch = { portfolio: { id: number; name: string }; companies: Company[] };

/**
 * forbidden: the portfolio is not the user's own (403). portfolio_changed: the search sent a portfolio that is no
 * longer the current one (409; the server decides this). failed: anything else.
 */
export class ApiError extends Error {
  constructor(public kind: "forbidden" | "portfolio_changed" | "failed") {
    super(kind);
  }
}

async function send(url: string, init: RequestInit = {}): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(url, { ...init, headers: { Accept: "application/json", ...init.headers } });
  } catch {
    throw new ApiError("failed");
  }
  if (response.status === 401) {
    // Signed out: sign in again and come back to the SPA. The page is going away, so never settle.
    location.assign("/?returnUrl=/app/");
    return new Promise<Response>(() => {});
  }
  if (response.status === 403) throw new ApiError("forbidden");
  if (response.status === 409) {
    const body: { reason?: string } | null = await response.json().catch(() => null);
    if (body?.reason === "portfolio_changed") throw new ApiError("portfolio_changed");
  }
  if (!response.ok) throw new ApiError("failed");
  return response;
}

async function get<T>(url: string, headers: Record<string, string> = {}): Promise<T> {
  return (await send(url, { headers })).json();
}

async function put(url: string, body: unknown): Promise<void> {
  await send(url, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
}

export const getMe = () => get<Me>("/api/me");

/** portfolioId: the portfolio the page shows. The server answers 409 (portfolio_changed) when it is no longer the current one. */
export const searchCompanies = (q: string, portfolioId: number) =>
  get<CompanySearch>(`/api/companies?q=${encodeURIComponent(q)}`, { "X-Portfolio-Id": String(portfolioId) });

export const setPortfolio = (portfolioId: number) => put("/api/me/settings/portfolio", { portfolioId });

export const setMode = (mode: string) => put("/api/me/settings/mode", { mode });
