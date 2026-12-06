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
/// Validates crawl destinations against SSRF targets. Every DNS answer must
/// pass the address policy. Redirect targets must be validated independently.
/// The HTTP transport must pin each connection to one of ResolvedAddresses.
/// </summary>
public sealed class CrawlTargetValidator(IDnsResolver dnsResolver)
{
    private static readonly IPAddress Ipv6GlobalUnicastPrefix = IPAddress.Parse("2000::");

    // Conservative denylist within the global-unicast allocation. The complete
    // 2001::/23 IETF assignment block is denied rather than trying to support
    // individual protocol anycast and special-purpose exceptions.
    private static readonly (IPAddress Network, int PrefixLength)[] NonPublicIpv6Prefixes =
    [
        (IPAddress.Parse("2001::"), 23),
        (IPAddress.Parse("2001:db8::"), 32),
        (IPAddress.Parse("2002::"), 16),
        (IPAddress.Parse("2620:4f:8000::"), 48),
        (IPAddress.Parse("2d00::"), 8),
        (IPAddress.Parse("2e00::"), 7),
        (IPAddress.Parse("3000::"), 5),
        (IPAddress.Parse("3800::"), 6),
        (IPAddress.Parse("3c00::"), 7),
        (IPAddress.Parse("3e00::"), 8),
        (IPAddress.Parse("3f00::"), 9),
        (IPAddress.Parse("3f80::"), 10),
        (IPAddress.Parse("3fc0::"), 11),
        (IPAddress.Parse("3fe0::"), 12),
        (IPAddress.Parse("3ff0::"), 13),
        (IPAddress.Parse("3ff8::"), 14),
        (IPAddress.Parse("3ffc::"), 15),
        (IPAddress.Parse("3ffe::"), 16),
        (IPAddress.Parse("3fff::"), 20)
    ];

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
        // selecting a public answer while a private or special-use answer remains.
        if (addresses.Any(address => !IsPublicAddress(address)))
            return CrawlTargetValidationResult.Reject("NON_PUBLIC_DNS_ANSWER", "The hostname resolves to a private, reserved or special-use address.");

        return CrawlTargetValidationResult.Allow(uri, addresses);
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        // Normalize mapped addresses before applying the IPv4 policy. This
        // prevents IPv4-mapped IPv6 from bypassing IPv4 private-range checks.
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
            // IANA defines 2000::/3 as the currently assignable IPv6
            // global-unicast space. All other IPv6 address space is denied.
            if (!IsInPrefix(address, Ipv6GlobalUnicastPrefix, 3))
                return false;

            // Deny IANA special-purpose and reserved allocations within
            // 2000::/3, including documentation, 6to4, protocol assignments,
            // AS112, and the unallocated high-end portions of the GUA block.
            return !NonPublicIpv6Prefixes.Any(prefix =>
                IsInPrefix(address, prefix.Network, prefix.PrefixLength));
        }

        return false;
    }

    private static bool IsInPrefix(IPAddress address, IPAddress network, int prefixLength)
    {
        var addressBytes = address.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();

        if (addressBytes.Length != networkBytes.Length)
            return false;

        var wholeBytes = prefixLength / 8;
        for (var index = 0; index < wholeBytes; index++)
        {
            if (addressBytes[index] != networkBytes[index])
                return false;
        }

        var remainingBits = prefixLength % 8;
        if (remainingBits == 0)
            return true;

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (addressBytes[wholeBytes] & mask) == (networkBytes[wholeBytes] & mask);
    }

    private static bool IsBlockedHostName(string host) =>
        host.Equals("localhost", StringComparison.Ordinal) ||
        host.EndsWith(".localhost", StringComparison.Ordinal) ||
        host.EndsWith(".local", StringComparison.Ordinal) ||
        host.EndsWith(".internal", StringComparison.Ordinal) ||
        host.EndsWith(".test", StringComparison.Ordinal) ||
        host.EndsWith(".onion", StringComparison.Ordinal);
}
