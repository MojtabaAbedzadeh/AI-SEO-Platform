import type { PageDetail, PageList, Session, Site, Tenant, User } from "../types";

const base = (import.meta.env.VITE_API_BASE_URL ?? "").replace(/\/$/, "");
type Envelope<T> = { data: T };
type Options = { method?: string; token?: string; tenantId?: string; body?: unknown };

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
  const result = await request<Envelope<Omit<Session, "activeTenantId">>>(
    "/api/v1/auth/login", { method: "POST", body: { email, password } }
  );
  return { ...result.data, activeTenantId: result.data.tenants[0]?.id ?? "" };
}
export async function currentUser(session: Session): Promise<{ user: User; tenants: Tenant[] }> {
  const result = await request<Envelope<{ user: User; tenants: Tenant[] }>>(
    "/api/v1/auth/me", { token: session.accessToken }
  );
  return result.data;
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
  const result = await request<Envelope<{ crawlQueueEntryId: string; status: string; duplicate: boolean }>>(
    "/api/v1/sites/" + siteId + "/crawl",
    { method: "POST", token: session.accessToken, tenantId: session.activeTenantId }
  );
  return result.data;
}
export async function listPages(session: Session, siteId: string): Promise<PageList> {
  const result = await request<Envelope<PageList>>(
    "/api/v1/sites/" + siteId + "/pages?page=1&pageSize=50",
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