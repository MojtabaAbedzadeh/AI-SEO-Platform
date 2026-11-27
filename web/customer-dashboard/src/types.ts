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
export interface SeoCategoryScore {
  category: string | number;
  weight: number;
  score: number | null;
  assessedWeight: number;
  applicableRules: number;
  totalScoringRules: number;
  coveragePercent: number;
}
export interface SeoScoreDetails {
  overallScore?: number | null;
  coveragePercent?: number;
  categories?: SeoCategoryScore[];
  issues?: Issue[];
  scoringVersion?: string;
  [key: string]: unknown;
}
export interface PageCollection<T> {
  totalCount: number;
  items: T[];
}
export interface PageHeading {
  level: string;
  text: string;
}
export interface PageLink {
  url: string;
  anchorText: string;
  rel: string;
  isInternal: boolean;
  isNoFollow: boolean;
}
export interface PageImage {
  url: string;
  altText: string;
  hasAltAttribute: boolean;
}
export interface AlternateLanguage {
  language: string;
  url: string;
}
export interface StructuredData {
  jsonLd: unknown;
  types: string[];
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
  seoScoreDetails: SeoScoreDetails | null;
  crawledAt: string;
}
export interface CrawlRun {
  id: string;
  status: string;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  totalPages: number;
  processedPages: number;
  successfulPages: number;
  failedPages: number;
  averageSeoScore: number | null;
  averageCoveragePercent: number | null;
}
export interface CrawlRunList {
  siteId: string;
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  items: CrawlRun[];
}

export interface CrawlIssueOccurrence {
  pageResultId: string;
  requestedUrl: string;
  finalUrl: string;
  title: string;
  crawledAt: string;
  code: string;
  category: number;
  severity: number;
  message: string;
  recommendation: string;
  evidence: string | null;
}
export interface CrawlIssueSummary {
  issueOccurrences: number;
  distinctIssueTypes: number;
  affectedPages: number;
}
export interface CrawlIssueList {
  siteId: string;
  crawlRunId: string | null;
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  summary: CrawlIssueSummary;
  items: CrawlIssueOccurrence[];
}

export interface CrawlRunComparisonPage {
  normalizedUrl: string;
  fromUrl: string | null;
  toUrl: string | null;
  fromTitle: string | null;
  toTitle: string | null;
  fromSeoScore: number | null;
  toSeoScore: number | null;
  scoreDelta: number | null;
  changeType: "new" | "removed" | "unscored" | "improved" | "declined" | "unchanged" | string;
}
export interface CrawlRunComparisonSummary {
  matchedPages: number;
  improvedPages: number;
  declinedPages: number;
  unchangedPages: number;
  newPages: number;
  removedPages: number;
  unscoredPages: number;
  fromAverageSeoScore: number | null;
  toAverageSeoScore: number | null;
  averageSeoScoreDelta: number | null;
  fromAverageCoveragePercent: number | null;
  toAverageCoveragePercent: number | null;
}
export interface CrawlRunIssueComparison {
  code: string;
  category: number;
  severity: number;
  message: string;
  recommendation: string;
  evidence: string | null;
  fromAffectedPages: number;
  toAffectedPages: number;
  addedPageOccurrences: number;
  resolvedPageOccurrences: number;
  affectedPagesDelta: number;
  changeType: "new" | "resolved" | "increased" | "decreased" | "unchanged" | string;
}
export interface CrawlRunComparison {
  siteId: string;
  fromRunId: string;
  toRunId: string;
  summary: CrawlRunComparisonSummary;
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  items: CrawlRunComparisonPage[];
  issueChanges: CrawlRunIssueComparison[];
}
export interface PageList {
  siteId: string;
  crawlRunId: string | null;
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
  headings?: PageCollection<PageHeading>;
  links?: PageCollection<PageLink>;
  images?: PageCollection<PageImage>;
  alternateLanguages?: PageCollection<AlternateLanguage>;
  structuredData?: PageCollection<StructuredData>;
}