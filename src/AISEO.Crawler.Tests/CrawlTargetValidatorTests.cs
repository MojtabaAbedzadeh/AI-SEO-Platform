using System.Net;
using AISEO.Crawler.Security;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class CrawlTargetValidatorTests
{
    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://10.1.2.3")]
    [InlineData("http://172.16.0.1")]
    [InlineData("http://192.168.1.1")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://[::1]")]
    [InlineData("http://[fc00::1]")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://user:password@example.com")]
    [InlineData("http://localhost")]
    [InlineData("http://printer.local")]
    public async Task RejectsUnsafeTargets(string url)
    {
        var validator = new CrawlTargetValidator(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")));

        var result = await validator.ValidateAsync(url);

        Assert.False(result.IsAllowed);
        Assert.NotNull(result.ErrorCode);
    }

    [Fact]
    public async Task AllowsPublicHostWithOnlyPublicDnsAnswers()
    {
        var validator = new CrawlTargetValidator(new FakeDnsResolver(
            IPAddress.Parse("93.184.216.34"),
            IPAddress.Parse("2606:2800:220:1:248:1893:25c8:1946")));

        var result = await validator.ValidateAsync("https://example.com/blog");

        Assert.True(result.IsAllowed);
        Assert.Equal("https://example.com/blog", result.Uri!.ToString().TrimEnd('/'));
        Assert.Equal(2, result.ResolvedAddresses.Count);
    }

    [Fact]
    public async Task RejectsHostWhenAnyDnsAnswerIsPrivate()
    {
        var validator = new CrawlTargetValidator(new FakeDnsResolver(
            IPAddress.Parse("93.184.216.34"),
            IPAddress.Parse("10.0.0.8")));

        var result = await validator.ValidateAsync("https://mixed.example");

        Assert.False(result.IsAllowed);
        Assert.Equal("NON_PUBLIC_DNS_ANSWER", result.ErrorCode);
    }

    [Fact]
    public async Task RejectsHostWhenAnyDnsAnswerIsNonGlobalIpv6()
    {
        var validator = new CrawlTargetValidator(new FakeDnsResolver(
            IPAddress.Parse("2606:4700:4700::1111"),
            IPAddress.Parse("2001:db8::1")));

        var result = await validator.ValidateAsync("https://mixed-ipv6.example");

        Assert.False(result.IsAllowed);
        Assert.Equal("NON_PUBLIC_DNS_ANSWER", result.ErrorCode);
    }

    [Fact]
    public async Task RejectsHostWhenDnsReturnsNoAddresses()
    {
        var validator = new CrawlTargetValidator(new FakeDnsResolver());

        var result = await validator.ValidateAsync("https://empty.example");

        Assert.False(result.IsAllowed);
        Assert.Equal("DNS_NO_ADDRESSES", result.ErrorCode);
    }

    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("100.64.0.1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("2000::1", false)]
    [InlineData("2001::1", false)]
    [InlineData("2001:1::1", false)]
    [InlineData("2001:2::1", false)]
    [InlineData("2001:3::1", false)]
    [InlineData("2001:4:112::1", false)]
    [InlineData("2001:10::1", false)]
    [InlineData("2001:20::1", false)]
    [InlineData("2001:30::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("2002:c000:0201::1", false)]
    [InlineData("2620:4f:8000::1", false)]
    [InlineData("64:ff9b::c000:201", false)]
    [InlineData("64:ff9b:1::1", false)]
    [InlineData("100::1", false)]
    [InlineData("100:0:0:1::1", false)]
    [InlineData("3fff::1", false)]
    [InlineData("5f00::1", false)]
    [InlineData("2d00::1", false)]
    [InlineData("2e00::1", false)]
    [InlineData("3000::1", false)]
    [InlineData("3800::1", false)]
    [InlineData("3c00::1", false)]
    [InlineData("3e00::1", false)]
    [InlineData("3f00::1", false)]
    [InlineData("3f80::1", false)]
    [InlineData("3fc0::1", false)]
    [InlineData("3fe0::1", false)]
    [InlineData("3ff0::1", false)]
    [InlineData("3ff8::1", false)]
    [InlineData("3ffc::1", false)]
    [InlineData("3ffe::1", false)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("::ffff:93.184.216.34", true)]
    [InlineData("2001:200::1", true)]
    [InlineData("2001:400::1", true)]
    [InlineData("2001:600::1", true)]
    [InlineData("2001:800::1", true)]
    [InlineData("2001:c00::1", true)]
    [InlineData("2001:e00::1", true)]
    [InlineData("2001:1200::1", true)]
    [InlineData("2001:1400::1", true)]
    [InlineData("2001:1800::1", true)]
    [InlineData("2001:1a00::1", true)]
    [InlineData("2001:1c00::1", true)]
    [InlineData("2001:2000::1", true)]
    [InlineData("2001:4000::1", true)]
    [InlineData("2001:4200::1", true)]
    [InlineData("2001:4400::1", true)]
    [InlineData("2001:4600::1", true)]
    [InlineData("2001:4800::1", true)]
    [InlineData("2001:4a00::1", true)]
    [InlineData("2001:4c00::1", true)]
    [InlineData("2001:5000::1", true)]
    [InlineData("2001:8000::1", true)]
    [InlineData("2001:a000::1", true)]
    [InlineData("2001:b000::1", true)]
    [InlineData("2003::1", true)]
    [InlineData("2400::1", true)]
    [InlineData("2410::1", true)]
    [InlineData("2600::1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("2610::1", true)]
    [InlineData("2620::1", true)]
    [InlineData("2630::1", true)]
    [InlineData("2800::1", true)]
    [InlineData("2a00::1", true)]
    [InlineData("2a10::1", true)]
    [InlineData("2c00::1", true)]
    public void ClassifiesIpAddressRanges(string ip, bool expected)
    {
        Assert.Equal(expected, CrawlTargetValidator.IsPublicAddress(IPAddress.Parse(ip)));
    }

    private sealed class FakeDnsResolver(params IPAddress[] addresses) : IDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(addresses);
    }
}
