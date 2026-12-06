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
    // Explicitly allocated IPv6 global-unicast prefixes from the IANA
    // registry. Unlisted space inside 2000::/3 is reserved for future use.
    private static readonly (IPAddress Network, int PrefixLength)[] PublicIpv6Prefixes =
    [
        (IPAddress.Parse("2001:200::"), 23),
        (IPAddress.Parse("2001:400::"), 23),
        (IPAddress.Parse("2001:600::"), 23),
        (IPAddress.Parse("2001:800::"), 22),
        (IPAddress.Parse("2001:c00::"), 23),
        (IPAddress.Parse("2001:e00::"), 23),
        (IPAddress.Parse("2001:1200::"), 23),
        (IPAddress.Parse("2001:1400::"), 22),
        (IPAddress.Parse("2001:1800::"), 23),
        (IPAddress.Parse("2001:1a00::"), 23),
        (IPAddress.Parse("2001:1c00::"), 22),
        (IPAddress.Parse("2001:2000::"), 19),
        (IPAddress.Parse("2001:4000::"), 23),
        (IPAddress.Parse("2001:4200::"), 23),
        (IPAddress.Parse("2001:4400::"), 23),
        (IPAddress.Parse("2001:4600::"), 23),
        (IPAddress.Parse("2001:4800::"), 23),
        (IPAddress.Parse("2001:4a00::"), 23),
        (IPAddress.Parse("2001:4c00::"), 23),
        (IPAddress.Parse("2001:5000::"), 20),
        (IPAddress.Parse("2001:8000::"), 19),
        (IPAddress.Parse("2001:a000::"), 20),
        (IPAddress.Parse("2001:b000::"), 20),
        (IPAddress.Parse("2003::"), 18),
        (IPAddress.Parse("2400::"), 12),
        (IPAddress.Parse("2410::"), 12),
        (IPAddress.Parse("2600::"), 12),
        (IPAddress.Parse("2610::"), 23),
        (IPAddress.Parse("2620::"), 23),
        (IPAddress.Parse("2630::"), 12),
        (IPAddress.Parse("2800::"), 12),
        (IPAddress.Parse("2a00::"), 12),
        (IPAddress.Parse("2a10::"), 12),
        (IPAddress.Parse("2c00::"), 12)
    ];

    // Special-purpose prefixes that overlap otherwise allocated GUA ranges.
    private static readonly (IPAddress Network, int PrefixLength)[] NonPublicIpv6Prefixes =
    [
        (IPAddress.Parse("2001:db8::"), 32),
        (IPAddress.Parse("2620:4f:8000::"), 48)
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
            // Require membership in an explicitly allocated IANA global-unicast
            // prefix. This also rejects unallocated space reserved for future use.
            if (!PublicIpv6Prefixes.Any(prefix =>
                    IsInPrefix(address, prefix.Network, prefix.PrefixLength)))
                return false;

            // A few special-purpose allocations overlap RIR-delegated prefixes.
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
