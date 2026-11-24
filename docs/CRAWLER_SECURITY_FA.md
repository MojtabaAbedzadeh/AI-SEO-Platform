# Crawler SSRF protection

The crawler must treat every user-supplied URL and every redirect target as untrusted.

## Current implementation

`AISEO.Crawler.Security.CrawlTargetValidator`:

- Accepts only absolute HTTP and HTTPS URLs.
- Rejects embedded URL credentials.
- Rejects localhost, local/internal/test/onion hostnames.
- Rejects private, loopback, link-local, multicast, documentation and reserved IP ranges.
- Resolves DNS and rejects a hostname if any returned address is non-public.
- Propagates request cancellation and fails closed on DNS errors.

## Critical transport requirement

Validation alone does not prevent DNS rebinding. The future HTTP transport MUST connect to one of the validated IP addresses directly while preserving the original hostname for TLS SNI and the HTTP Host header. It must not perform a second uncontrolled DNS lookup. Automatic redirects must be disabled; each Location target must be parsed and passed through this validator again before opening a new connection.

Do not expose an API endpoint that fetches arbitrary URLs until the transport pinning and redirect revalidation are implemented and integration-tested.

## Tests

Run:

```bash
dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release
```

The tests use a fake DNS resolver and do not require public network access.
