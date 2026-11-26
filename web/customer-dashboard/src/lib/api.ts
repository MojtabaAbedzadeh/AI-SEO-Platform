import type { CrawlIssueList, CrawlRunComparison, CrawlRunList, PageDetail, PageList, Session, Site, Tenant, User } from "../types";

const base = (import.meta.env.VITE_API_BASE_URL ?? "").replace(/\/$/, "");
type Envelope<T> = { data: T };
type Options = { method?: string; token?: string; tenantId?: string; body?: unknown };

type AuthPayload = Partial<Session> & {
  id?: string;
  email?: string;
  displayName?: string;
};

function normalizeUser(data: AuthPayload): User {
  const user = data.user ?? (
    data.id && data.email && typeof data.displayName === "string"
      ? { id: data.id, email: data.email, displayName: data.displayName }
      : undefined
  );

  if (!user || !user.id || !user.email || typeof user.displayName !== "string") {
    throw new Error("پاسخ احراز هویت فاقد اطلاعات معتبر کاربر است.");
  }

  return user;
}

async function request<T>(path: string, options: Options = {}): Promise<T> {
  const headers = new Headers({ Accept: "application/json" });
  if (options.body !== undefined) headers.set("Content-Type", "application/json");
  if (options.token) headers.set("Authorization", "Bearer " + options.token);
  if (options.tenantId) headers.set("X-Tenant-ID", options.tenantId);
  const response = await fetch(base + path, {
    method: options.method ?? "GET",
    headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body)
  });
  const payload = await response.json().catch(() => null);
  if (!response.ok) {
    throw new Error(payload?.error?.message ?? payload?.title ?? "ارتباط با سرور ناموفق بود.");
  }
  return payload as T;
}

export async function signIn(email: string, password: string): Promise<Session> {
  const result = await request<Envelope<AuthPayload>>(
    "/api/v1/auth/login", { method: "POST", body: { email, password } }
  );
  const data = result.data;
  const tenants = Array.isArray(data.tenants) ? data.tenants : [];

  if (!data.accessToken) {
    throw new Error("پاسخ ورود فاقد توکن دسترسی است.");
  }

  return {
    accessToken: data.accessToken,
    tokenType: data.tokenType ?? "Bearer",
    expiresAtUtc: data.expiresAtUtc ?? "",
    user: normalizeUser(data),
    tenants,
    activeTenantId: tenants[0]?.id ?? ""
  };
}

export async function currentUser(session: Session): Promise<{ user: User; tenants: Tenant[] }> {
  const result = await request<Envelope<AuthPayload>>(
    "/api/v1/auth/me", { token: session.accessToken }
  );
  const data = result.data;

  return {
    user: normalizeUser(data),
    tenants: Array.isArray(data.tenants) ? data.tenants : session.tenants
  };
}

export async function listSites(session: Session): Promise<Site[]> {
  const result = await request<Envelope<Site[]>>("/api/v1/sites", {
    token: session.accessToken, tenantId: session.activeTenantId
  });
  return result.data;
}
export async function addSite(session: Session, input: { name: string; url: string }): Promise<Site> {
  const result = await request<Envelope<Site>>("/api/v1/sites", {
    method: "POST", token: session.accessToken, tenantId: session.activeTenantId,
    body: { ...input, cmsType: "wordpress" }
  });
  return result.data;
}
export async function crawlSite(session: Session, siteId: string) {
  const result = await request<Envelope<{ crawlRunId: string | null; crawlQueueEntryId: string | null; status: string; duplicate: boolean }>>(
    "/api/v1/sites/" + siteId + "/crawl",
    { method: "POST", token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}
export async function listCrawlRuns(session: Session, siteId: string, page = 1): Promise<CrawlRunList> {
  const result = await request<Envelope<CrawlRunList>>(
    "/api/v1/sites/" + encodeURIComponent(siteId) + "/crawls?page=" + page + "&pageSize=50",
    { token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}

export async function compareCrawlRuns(
  session: Session,
  siteId: string,
  fromRunId: string,
  toRunId: string,
  page = 1
): Promise<CrawlRunComparison> {
  const query = new URLSearchParams({
    fromRunId,
    toRunId,
    page: String(page),
    pageSize: "20"
  });
  const result = await request<Envelope<CrawlRunComparison>>(
    "/api/v1/sites/" + encodeURIComponent(siteId) + "/crawls/compare?" + query.toString(),
    { token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}
export async function listCrawlIssues(
  session: Session,
  siteId: string,
  crawlRunId?: string,
  page = 1,
  filters: { severity?: number; category?: number; search?: string } = {}
): Promise<CrawlIssueList> {
  const query = new URLSearchParams({
    page: String(page),
    pageSize: "25"
  });
  if (crawlRunId) query.set("crawlRunId", crawlRunId);
  if (filters.severity != null) query.set("severity", String(filters.severity));
  if (filters.category != null) query.set("category", String(filters.category));
  if (filters.search?.trim()) query.set("search", filters.search.trim());

  const result = await request<Envelope<CrawlIssueList>>(
    "/api/v1/sites/" + encodeURIComponent(siteId) + "/issues?" + query.toString(),
    { token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}

export async function listPages(
  session: Session,
  siteId: string,
  page = 1,
  crawlRunId?: string
): Promise<PageList> {
  const runQuery = crawlRunId ? "&crawlRunId=" + encodeURIComponent(crawlRunId) : "";
  const result = await request<Envelope<PageList>>(
    "/api/v1/sites/" + encodeURIComponent(siteId) + "/pages?page=" + page + "&pageSize=50" + runQuery,
    { token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}
export async function pageDetail(session: Session, siteId: string, pageId: string): Promise<PageDetail> {
  const result = await request<Envelope<PageDetail>>(
    "/api/v1/sites/" + siteId + "/pages/" + pageId,
    { token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}
