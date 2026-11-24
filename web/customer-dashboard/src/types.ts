export interface Tenant {
  id: string;
  name: string;
  slug: string;
  role: string;
}
export interface User {
  id: string;
  email: string;
  displayName: string;
}
export interface Session {
  accessToken: string;
  tokenType: string;
  expiresAtUtc: string;
  user: User;
  tenants: Tenant[];
  activeTenantId: string;
}
export interface Site {
  id: string;
  tenantId: string;
  name: string;
  canonicalUrl: string;
  normalizedDomain: string;
  cmsType: string;
  status: string;
  createdAt: string;
}
export interface Issue {
  code: string;
  category: string | number;
  severity: string | number;
  message: string;
  recommendation: string;
  evidence?: string | null;
}
export interface Page {
  id: string;
  crawlQueueId: string;
  requestedUrl: string;
  finalUrl: string;
  httpStatus: number | null;
  title: string;
  metaDescription: string;
  canonicalUrl: string;
  wordCount: number;
  seoScore: number | null;
  seoCoveragePercent: number;
  seoScoringVersion: string;
  seoScoreDetails: Record<string, unknown> | null;
  crawledAt: string;
}
export interface PageList {
  siteId: string;
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  items: Page[];
}
export interface PageDetail extends Page {
  contentType?: string | null;
  robots?: string;
  language?: string;
  analysis?: Record<string, unknown> | null;
}