# Robots.txt, sitemap discovery and page directives

This document describes the durable crawler's crawl-policy layer.

## robots.txt

- The worker retrieves /robots.txt once per origin and caches the parsed policy.
- The HTTP request uses the same DNS validation, pinned-IP connection, bounded response reader and manually validated redirects as page fetches.
- The default maximum robots response is 512 KiB. The successful/unavailable cache defaults to 10 minutes; failed-policy cache defaults to 2 minutes.
- A 404 or 410 means no robots file is published and permits crawling.
- 401/403, other non-success responses, 5xx, network/timeout errors, unsupported media types and malformed-only files fail closed.
- The configured CrawlWorker:UserAgent product token selects the most-specific matching user-agent group. The wildcard group is used only when no specific group matches.
- The longest matching path rule wins. Allow wins ties. * matches arbitrary path text and a terminal $ anchors the rule at the end of the path/query.
- Empty Disallow values are ignored. Unknown extension directives, including Crawl-delay, are ignored.
- Sitemap: declarations are collected independently of user-agent groups.

Configuration:

\`\`\`json
{
  "CrawlWorker": {
    "UserAgent": "AISEO-Crawler"
  },
  "RobotsTxt": {
    "MaxResponseBytes": 524288,
    "CacheMinutes": 10,
    "FailureCacheMinutes": 2
  }
}
\`\`\`

## Sitemap discovery

Sitemaps are discovered from Sitemap: directives in robots.txt and from the conventional /sitemap.xml and /sitemap_index.xml locations.

- Both sitemap URL sets and sitemap indexes are supported.
- Sitemap indexes are followed to a configurable maximum depth.
- XML parsing prohibits DTDs and external entity resolution.
- Documents, index depth, number of sitemap documents, response bytes and total discovered URLs are bounded.
- Sitemap documents and listed page URLs must remain on the site's exact origin (scheme, host and port).
- Sitemap fetches and page URLs are checked against the robots policy before fetching or enqueueing.
- A sitemap resource that redirects to another origin is rejected.
- Duplicate sitemap and page URLs are normalized and removed.
- Malformed or unavailable sitemap resources are recorded as discovery diagnostics; they do not bypass robots policy.

Default limits:

\`\`\`json
{
  "SitemapDiscovery": {
    "MaxResponseBytes": 2097152,
    "MaxSitemapsPerOrigin": 10,
    "MaxUrlsPerOrigin": 10000,
    "MaxIndexDepth": 5,
    "CacheMinutes": 20
  }
}
\`\`\`

A discovery result with errors is cached for at most five minutes to permit earlier retry. A clean result uses the configured cache duration.

## Page-level directives

The HTML parser extracts:

- Generic meta name="robots" directives.
- Meta directives addressed to the configured crawler product token.
- Matching generic and agent-specific X-Robots-Tag response headers.

noindex and nofollow are restrictive: none implies both. A later index or follow does not cancel a restrictive directive. Other directives are retained for observability.

- noindex does not prevent fetching the page; it is stored and passed to SEO scoring.
- Page-level nofollow prevents all outgoing links from being enqueued.
- Individual link-level rel="nofollow" links are not enqueued.
- Sitemap URLs are independent discovery sources and are still evaluated against robots.txt.

## Persistence and diagnostics

- crawl_queue.discovery_source records seed, html_link or sitemap.
- crawl_queue.discovered_from_url records the source page or sitemap URL.
- A robots-disallowed queue item is marked skipped with ROBOTS_DISALLOWED; it is not counted as a crawl failure.
- crawl_page_results stores the raw and effective robots directives, noindex, nofollow, robots policy status/decision, and discovery source.
- Structured logs report robots decisions, sitemap counts, rejected URLs and sitemap errors.

## Tests

\`\`\`bash
dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release
dotnet test src/AISEO.Infrastructure.Tests/AISEO.Infrastructure.Tests.csproj --configuration Release
dotnet build src/AISEO.Worker/AISEO.Worker.csproj --configuration Release
\`\`\`

Tests use fake DNS resolvers and HTTP handlers. They do not require public network access.
