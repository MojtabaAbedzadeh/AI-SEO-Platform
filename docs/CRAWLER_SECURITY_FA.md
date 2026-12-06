# Crawler SSRF protection

The crawler must treat every user-supplied URL and every redirect target as untrusted.

## Current implementation

\`AISEO.Crawler.Security.CrawlTargetValidator\`:

- Accepts only absolute HTTP and HTTPS URLs.
- Rejects embedded URL credentials.
- Rejects localhost, local/internal/test/onion hostnames.
- Rejects private, loopback, link-local, multicast, documentation and reserved IP ranges.
- Resolves DNS and rejects a hostname if any returned address is non-public.
- Propagates request cancellation and fails closed on DNS errors.
- Normalizes IPv4-mapped IPv6 addresses and applies the IPv4 address policy to the embedded address.
- Accepts IPv6 only from the global-unicast allocation \`2000::/3\`, subject to the explicit denylist below.

## IPv6 address policy

The IPv6 policy is allowlist-first: an address must be inside \`2000::/3\`. IPv6 addresses outside that allocation are rejected, including unspecified, loopback, IPv4-compatible, translation, discard-only, unique-local, link-local, site-local and multicast ranges.

The policy additionally rejects these prefixes within the global-unicast allocation:

- \`2001::/23\`: IANA protocol-assignment block; denied as a whole rather than allowing individual anycast or protocol-specific exceptions.
- \`2001:db8::/32\` and \`3fff::/20\`: documentation.
- \`2002::/16\`: 6to4 transition addresses.
- \`2620:4f:8000::/48\`: AS112 special-purpose service.
- \`2d00::/8\`, \`2e00::/7\`, \`3000::/5\`, \`3800::/6\`, \`3c00::/7\`, \`3e00::/8\`, \`3f00::/9\`, \`3f80::/10\`, \`3fc0::/11\`, \`3fe0::/12\`, \`3ff0::/13\`, \`3ff8::/14\`, \`3ffc::/15\` and \`3ffe::/16\`: IANA-reserved portions of the global-unicast block.

This is intentionally conservative. Some more-specific protocol or anycast allocations inside \`2001::/23\` are marked globally reachable by IANA, but the crawler does not need those destinations and rejects the parent allocation to reduce SSRF attack surface. IPv4-mapped IPv6 is the exception to normalization: it is converted to IPv4 and evaluated using the existing IPv4 policy. NAT64 translation prefixes are not accepted.

Reference registries (IANA, last checked 2026-12-06):

- [IPv6 Address Space](https://www.iana.org/assignments/ipv6-address-space)
- [IPv6 Global Unicast Address Assignments](https://www.iana.org/assignments/ipv6-unicast-address-assignments)
- [IPv6 Special-Purpose Address Registry](https://www.iana.org/assignments/iana-ipv6-special-registry)

## DNS and redirect behavior

- Every DNS answer must pass the address policy. If a hostname resolves to a mix of public and prohibited addresses, the entire hostname is rejected.
- Every redirect target must be parsed and validated again before a new connection is opened.
- The transport must connect only to a validated address and preserve the original hostname for TLS SNI and the HTTP Host header.
- Automatic redirects must remain disabled so an unvalidated redirect cannot trigger a connection.

## Tests

Run:

\`\`\`bash
dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release
\`\`\`

The tests use a fake DNS resolver and do not require public network access.
