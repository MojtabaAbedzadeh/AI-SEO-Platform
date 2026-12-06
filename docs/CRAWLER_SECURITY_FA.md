# Crawler SSRF protection

The crawler must treat every user-supplied URL and every redirect target as untrusted.

## Current implementation

AISEO.Crawler.Security.CrawlTargetValidator:

- Accepts only absolute HTTP and HTTPS URLs.
- Rejects embedded URL credentials.
- Rejects localhost, local/internal/test/onion hostnames.
- Rejects private, loopback, link-local, multicast, documentation and reserved IP ranges.
- Resolves DNS and rejects a hostname if any returned address is non-public.
- Propagates request cancellation and fails closed on DNS errors.
- Normalizes IPv4-mapped IPv6 addresses and applies the IPv4 address policy to the embedded address.
- Accepts IPv6 only when it falls inside an explicitly allocated IANA global-unicast prefix and outside the special-purpose exclusions.

## IPv6 address policy

The IPv6 policy is stricter than checking the broad 2000::/3 boundary. IANA states that unlisted portions of 2000::/3 are reserved for future allocation. The crawler therefore allows only the delegated prefixes in the IANA IPv6 Global Unicast Address Assignments registry. The explicit prefix list is maintained in CrawlTargetValidator.PublicIpv6Prefixes.

Special-purpose subranges that overlap those delegated prefixes are denied:

- 2001:db8::/32: documentation.
- 2620:4f:8000::/48: AS112 special-purpose service.

All other special-purpose and non-allocated ranges are rejected by default. This includes the complete 2001::/23 IANA protocol-assignment block, 2002::/16 6to4, NAT64 translation prefixes, discard-only and dummy prefixes, 3fff::/20 documentation, 5f00::/16 SRv6 SIDs, ULA, link-local, site-local, multicast, and unallocated high-end portions of 2000::/3.

This policy is intentionally conservative. Some more-specific protocol or anycast allocations inside 2001::/23 are marked globally reachable by IANA, but the crawler does not need those destinations and does not allow that parent block. IPv4-mapped IPv6 is normalized to IPv4 and evaluated using the existing IPv4 policy.

IANA references (the global-unicast assignment table was last updated 2025-10-10; the special-purpose registry was last updated 2025-10-09):

- https://www.iana.org/assignments/ipv6-address-space
- https://www.iana.org/assignments/ipv6-unicast-address-assignments
- https://www.iana.org/assignments/iana-ipv6-special-registry

## DNS and redirect behavior

- Every DNS answer must pass the address policy. If a hostname resolves to a mix of public and prohibited addresses, the entire hostname is rejected.
- Every redirect target must be parsed and validated again before a new connection is opened.
- The transport must connect only to a validated address and preserve the original hostname for TLS SNI and the HTTP Host header.
- Automatic redirects must remain disabled so an unvalidated redirect cannot trigger a connection.

## Tests

Run:

dotnet test src/AISEO.Crawler.Tests/AISEO.Crawler.Tests.csproj --configuration Release

The tests use a fake DNS resolver and do not require public network access.