# Crawl URL frontier

The crawl frontier is a bounded, in-memory queue for a single site origin.

## Current behavior

- Starts with the configured site URL at depth zero.
- Accepts only absolute HTTP/HTTPS links on the exact same origin (scheme, host and port).
- Normalizes fragments and default ports for deduplication while preserving query strings.
- Skips `nofollow` links by default; page-level nofollow suppresses all outgoing links.
- Uses the origin's robots policy before URL admission; the durable worker also applies the same policy before page fetch.
- Enforces maximum depth and unique page count.
- Uses breadth-first ordering and preserves discovery order at equal depth.
- Exposes a snapshot of discovered, pending, dequeued and rejected counts.

## Deliberate boundaries

This is an in-memory frontier, not a durable distributed queue. A process restart loses pending URLs. It does not itself retrieve robots.txt or sitemaps; those are coordinated by the durable worker. Crawl-delay, per-host throttling and lease renewal remain follow-up work. Those concerns must be added before production crawling.

## Test

```powershell
dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release
```
