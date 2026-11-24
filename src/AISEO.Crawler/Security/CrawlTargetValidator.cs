using System.Net;
using System.Net.Sockets;

namespace AISEO.Crawler.Security;

public interface IDnsResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken);
}

public sealed class SystemDnsResolver : IDnsResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        Dns.GetHostAddressesAsync(host, cancellationToken);
}

public sealed record CrawlTargetValidationResult(
    bool IsAllowed,
    Uri? Uri,
    IReadOnlyList<IPAddress> ResolvedAddresses,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static CrawlTargetValidationResult Reject(string code, string message) =>
        new(false, null, Array.Empty<IPAddress>(), code, message);

    public static CrawlTargetValidationResult Allow(Uri uri, IReadOnlyList<IPAddress> addresses) =>
        new(true, uri, addresses, null, null);
}

/// <summary>
/// Validates crawl destinations against SSRF targets. Call immediately before
/// each network connection and revalidate every redirect. A future HTTP
/// transport must pin the connection to one of ResolvedAddresses to prevent
/// DNS rebinding between validation and connection.
/// </summary>
public sealed class CrawlTargetValidator(IDnsResolver dnsResolver)
{
    public async Task<CrawlTargetValidationResult> ValidateAsync(
        string? input,
        CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri))
            return CrawlTargetValidationResult.Reject("INVALID_URL", "A valid absolute URL is required.");

        if (uri.Scheme is not ("http" or "https") ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            return CrawlTargetValidationResult.Reject("UNSUPPORTED_URL", "Only HTTP(S) URLs without embedded credentials are allowed.");

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (IsBlockedHostName(host))
            return CrawlTargetValidationResult.Reject("NON_PUBLIC_HOST", "Local and reserved hostnames cannot be crawled.");

        if (IPAddress.TryParse(host, out var literalAddress))
        {
            if (!IsPublicAddress(literalAddress))
                return CrawlTargetValidationResult.Reject("NON_PUBLIC_ADDRESS", "Private, loopback, link-local or reserved IP addresses cannot be crawled.");

            return CrawlTargetValidationResult.Allow(uri, new[] { literalAddress });
        }

        IPAddress[] addresses;
        try
        {
            addresses = await dnsResolver.ResolveAsync(host, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (SocketException)
        {
            return CrawlTargetValidationResult.Reject("DNS_RESOLUTION_FAILED", "The target hostname could not be resolved.");
        }

        if (addresses.Length == 0)
            return CrawlTargetValidationResult.Reject("DNS_NO_ADDRESSES", "The target hostname did not resolve to an IP address.");

        // Reject the entire host if even one answer is non-public. This avoids
        // selecting a public answer while a private answer remains available.
        if (addresses.Any(address => !IsPublicAddress(address)))
            return CrawlTargetValidationResult.Reject("NON_PUBLIC_DNS_ANSWER", "The hostname resolves to a private or reserved address.");

        return CrawlTargetValidationResult.Allow(uri, addresses);
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address) ||
            address.Equals(IPAddress.Any) ||
            address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal ||
            address.IsIPv6Multicast)
            return false;

        var bytes = address.GetAddressBytes();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var a = bytes[0];
            var b = bytes[1];
            var c = bytes[2];

            return !(a == 0 ||
                     a == 10 ||
                     a == 127 ||
                     (a == 100 && b is >= 64 and <= 127) ||
                     (a == 169 && b == 254) ||
                     (a == 172 && b is >= 16 and <= 31) ||
                     (a == 192 && b == 168) ||
                     (a == 192 && b == 0 && c == 0) ||
                     (a == 192 && b == 0 && c == 2) ||
                     (a == 192 && b == 88 && c == 99) ||
                     (a == 198 && b is 18 or 19) ||
                     (a == 198 && b == 51 && c == 100) ||
                     (a == 203 && b == 0 && c == 113) ||
                     a >= 224);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            // IPv6 unique-local fc00::/7 and documentation 2001:db8::/32.
            var uniqueLocal = (bytes[0] & 0xFE) == 0xFC;
            var documentation = bytes[0] == 0x20 && bytes[1] == 0x01 &&
                                bytes[2] == 0x0D && bytes[3] == 0xB8;
            return !uniqueLocal && !documentation;
        }

        return false;
    }

    private static bool IsBlockedHostName(string host) =>
        host.Equals("localhost", StringComparison.Ordinal) ||
        host.EndsWith(".localhost", StringComparison.Ordinal) ||
        host.EndsWith(".local", StringComparison.Ordinal) ||
        host.EndsWith(".internal", StringComparison.Ordinal) ||
        host.EndsWith(".test", StringComparison.Ordinal) ||
        host.EndsWith(".onion", StringComparison.Ordinal);
}
