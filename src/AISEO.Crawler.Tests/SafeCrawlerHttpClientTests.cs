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

        Assert.False(result.IsHtmlResponse);
        Assert.Equal("NON_PUBLIC_DNS_ANSWER", result.ErrorCode);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public async Task RejectsNonStandardPort()
    {
        var factory = new RecordingHandlerFactory();
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com:8443");

        Assert.False(result.IsHtmlResponse);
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

        Assert.False(result.IsHtmlResponse);
        Assert.Equal("NON_PUBLIC_ADDRESS", result.ErrorCode);
        Assert.Equal(1, factory.Created);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task FollowsPermanentAndTemporaryRedirects(HttpStatusCode redirectStatus)
    {
        var factory = new RecordingHandlerFactory(
            _ => new HttpResponseMessage(redirectStatus)
            {
                Headers = { Location = new Uri("/destination", UriKind.Relative) }
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/start");

        Assert.True(result.IsHtmlResponse);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("https://example.com/destination", result.FinalUri!.AbsoluteUri);
        Assert.Equal(1, result.RedirectCount);
        Assert.Equal(2, factory.Created);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(500)]
    public async Task ReturnsHtmlBodyForNonSuccessHttpStatus(int statusCode)
    {
        const string html = "<html><title>Not available</title><body>Page response</body></html>";
        var expectedStatus = (HttpStatusCode)statusCode;
        var factory = new RecordingHandlerFactory(_ =>
            new HttpResponseMessage(expectedStatus)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/missing");

        Assert.True(result.IsHtmlResponse);
        Assert.True(result.Success);
        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(html, Encoding.UTF8.GetString(result.Content!));
        Assert.Equal("text/html", result.ContentType);
        Assert.Null(result.ErrorCode);
        Assert.Null(result.ErrorMessage);
    }

    [Fact]
    public async Task PreservesFinalNonSuccessStatusAfterRedirect()
    {
        const string html = "<html><title>Gone</title></html>";
        var factory = new RecordingHandlerFactory(
            _ => new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("/gone", UriKind.Relative) }
            },
            _ => new HttpResponseMessage(HttpStatusCode.Gone)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/old");

        Assert.True(result.IsHtmlResponse);
        Assert.Equal(HttpStatusCode.Gone, result.StatusCode);
        Assert.Equal("https://example.com/gone", result.FinalUri!.AbsoluteUri);
        Assert.Equal(1, result.RedirectCount);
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

        Assert.False(result.IsHtmlResponse);
        Assert.Equal("RESPONSE_TOO_LARGE", result.ErrorCode);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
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

        Assert.False(result.IsHtmlResponse);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("UNSUPPORTED_CONTENT_TYPE", result.ErrorCode);
        Assert.Null(result.Content);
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

        Assert.True(result.IsHtmlResponse);
        Assert.Equal(html, Encoding.UTF8.GetString(result.Content!));
        Assert.Equal("text/html", result.ContentType);
    }

    [Fact]
    public async Task ConvertsConnectionFailureToTransportFailureWithoutHttpStatus()
    {
        var factory = new RecordingHandlerFactory(_ => throw new HttpRequestException("connection refused"));
        var client = CreateClient(new FakeDnsResolver(IPAddress.Parse("93.184.216.34")), factory);

        var result = await client.FetchAsync("https://example.com/");

        Assert.False(result.IsHtmlResponse);
        Assert.Null(result.StatusCode);
        Assert.Equal("HTTP_REQUEST_FAILED", result.ErrorCode);
    }

    [Fact]
    public async Task ConvertsRequestTimeoutToTransportFailureWithoutHttpStatus()
    {
        var factory = new DelayedHandlerFactory();
        var client = CreateClient(
            new FakeDnsResolver(IPAddress.Parse("93.184.216.34")),
            factory,
            new CrawlerFetchOptions { RequestTimeout = TimeSpan.FromMilliseconds(50) });

        var result = await client.FetchAsync("https://example.com/");

        Assert.False(result.IsHtmlResponse);
        Assert.Null(result.StatusCode);
        Assert.Equal("REQUEST_TIMEOUT", result.ErrorCode);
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

    private sealed class DelayedHandlerFactory : IPinnedHttpMessageHandlerFactory
    {
        public HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses) =>
            new DelayedHandler();
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
