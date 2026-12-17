export type Me = {
  name: string;
  idp: string;
  portfolio: { id: number; name: string };
  mode: string;
  session: { keyPrefix: string; renewedAt: string; expiresAt: string };
};

export type Company = { id: number; name: string; sector: string; country: string };

/** forbidden: the portfolio is not the user's own (403). failed: anything else. */
export class ApiError extends Error {
  constructor(public kind: "forbidden" | "failed") {
    super(kind);
  }
}

async function get<T>(url: string): Promise<T> {
  let response: Response;
  try {
    response = await fetch(url, { headers: { Accept: "application/json" } });
  } catch {
    throw new ApiError("failed");
  }
  if (response.status === 401) {
    // Signed out: sign in again and come back to the SPA. The page is going away, so never settle.
    location.assign("/?returnUrl=/app/");
    return new Promise<T>(() => {});
  }
  if (response.status === 403) throw new ApiError("forbidden");
  if (!response.ok) throw new ApiError("failed");
  return response.json();
}

export const getMe = () => get<Me>("/api/me");

export const searchCompanies = (q: string) => get<Company[]>(`/api/companies?q=${encodeURIComponent(q)}`);
