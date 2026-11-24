using System.Net;
using System.Net.Sockets;
using System.Text;
using AISEO.Crawler.Http;
using AISEO.Crawler.Security;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class SafeCrawlerHttpClientTests
{
    [Fact]
    public async Task RejectsPrivateTargetBeforeCreatingHandler()
    {
        var factory = new RecordingHandlerFactory();
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("127.0.0.1")), factory);

        var result = await client.FetchAsync("http://private.example");

        Assert.False(result.Success);
        Assert.Equal("NON_PUBLIC_DNS_ANSWER", result.ErrorCode);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task RejectsNonStandardPort()
    {
        var factory = new RecordingHandlerFactory();
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com:8443");

        Assert.False(result.Success);
        Assert.Equal("PORT_NOT_ALLOWED", result.ErrorCode);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task FollowsRedirectOnlyAfterValidatingNextTarget()
    {
        var factory = new RecordingHandlerFactory(
            _ => new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("http://127.0.0.1/admin") }
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/");

        Assert.False(result.Success);
        Assert.Equal("NON_PUBLIC_ADDRESS", result.ErrorCode);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task EnforcesMaximumResponseBodySize()
    {
        var factory = new RecordingHandlerFactory(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>123456789</html>", Encoding.UTF8, "text/html")
            };
            return response;
        });
        var client = CreateClient(
            new FakeDnsResolver(IPAddress.Parse("93.184.216.34")),
            factory,
            new CrawlerFetchOptions { MaxResponseBytes = 8 });

        var result = await client.FetchAsync("https://example.com/");

        Assert.False(result.Success);
        Assert.Equal("RESPONSE_TOO_LARGE", result.ErrorCode);
    }

    [Fact]
    public async Task RejectsNonHtmlContent()
    {
        var factory = new RecordingHandlerFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/");

        Assert.False(result.Success);
        Assert.Equal("UNSUPPORTED_CONTENT_TYPE", result.ErrorCode);
    }

    [Fact]
    public async Task ReturnsHtmlBodyForSuccessfulResponse()
    {
        const string html = "<html><title>Example</title></html>";
        var factory = new RecordingHandlerFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/");

        Assert.True(result.Success);
        Assert.Equal(html, Encoding.UTF8.GetString(result.Content!));
        Assert.Equal("text/html", result.ContentType);
    }

    private static SafeCrawlerHttpClient CreateClient(
        IDnsResolver resolver,
        IPinnedHttpMessageHandlerFactory factory,
        CrawlerFetchOptions? options = null) =>
        new(new CrawlTargetValidator(resolver), factory, options);

    private sealed class FakeDnsResolver(params IPAddress[] addresses) : IDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(addresses);
    }

    private sealed class RecordingHandlerFactory(params Func<HttpRequestMessage, HttpResponseMessage>[] responses)
        : IPinnedHttpMessageHandlerFactory
    {
        public int Created { get; private set; }

        public HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses)
        {
            Created++;
            var index = Created - 1;
            var response = index < responses.Length
                ? responses[index]
                : _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("<html></html>", Encoding.UTF8, "text/html")
                };
            return new StubHandler(response);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> response)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(response(request));
    }
}
