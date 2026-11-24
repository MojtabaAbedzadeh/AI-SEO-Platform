# Pinned HTTP transport

## Implemented

`SafeCrawlerHttpClient` is the first outbound HTTP transport for the crawler.

- Only HTTP and HTTPS are accepted.
- Only ports 80 and 443 are accepted.
- DNS is resolved and validated immediately before each request.
- The socket connects directly to one of the validated IP addresses using `SocketsHttpHandler.ConnectCallback`; the request URI retains the original hostname for TLS SNI and HTTP Host semantics.
- Automatic redirects, cookies and proxies are disabled.
- Redirects are followed manually and every destination is revalidated.
- Redirect loops and excessive redirects are rejected.
- Response headers and decompressed response bodies are bounded.
- Only HTML and XHTML responses are returned.
- Requests have a bounded timeout and support cancellation.

## Usage

```csharp
var validator = new CrawlTargetValidator(new SystemDnsResolver());
var transport = new SafeCrawlerHttpClient(
    validator,
    new PinnedSocketsHttpMessageHandlerFactory());

var result = await transport.FetchAsync("https://example.com/");
if (result.Success)
{
    // Pass result.Content to the HTML extraction pipeline.
}
```

## Important operational constraints

- Do not add a public arbitrary-fetch API until authentication, tenant quotas, audit logging and abuse controls are in place.
- Do not accept custom proxy settings from users.
- Do not increase response size, timeout or redirect limits without product-level limits and tests.
- The handler factory is created per redirect hop to avoid reusing a connection under a different validation result.
- Unit tests use a fake handler factory to validate policy and redirect behavior. They do not prove real socket routing, TLS behavior, or firewall behavior. Add isolated network integration tests before production use.
