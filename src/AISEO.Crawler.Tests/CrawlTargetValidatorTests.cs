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
    [InlineData("2001:db8::1", false)]
    [InlineData("2606:4700:4700::1111", true)]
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
