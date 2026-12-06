using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using AISEO.Crawler.Frontier;
using AISEO.Crawler.Http;
using AISEO.Crawler.Parsing;
using AISEO.Crawler.Robots;
using AISEO.Crawler.Security;
using AISEO.Crawler.Sitemaps;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class RobotsSitemapTests
{
    [Fact]
    public void RobotsRulesUseMostSpecificUserAgentGroup()
    {
        const string robots = """
            User-agent: *
            Disallow: /admin
            Allow: /admin/public$

            User-agent: AISEO-Crawler
            Disallow: /private
            Allow: /private/public$
            """;
        var policy = new RobotsTxtParser().Parse(robots);

        Assert.False(policy.IsAllowed(new Uri("https://example.com/admin"), "OtherBot"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/admin/public"), "OtherBot"));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/private"), "AISEO-Crawler/1.0"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/private/public"), "AISEO-Crawler/1.0"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/admin"), "AISEO-Crawler/1.0"));
    }

    [Fact]
    public void RobotsRulesSupportWildcardsEndAnchorsAndAllowTiePrecedence()
    {
        const string robots = """
            User-agent: *
            Disallow: /private*
            Allow: /private/public$
            Disallow: /*.pdf$
            Disallow: /equal*
            Allow: /equal$
            """;
        var policy = new RobotsTxtParser().Parse(robots);

        Assert.False(policy.IsAllowed(new Uri("https://example.com/private"), "AISEO-Crawler"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/private/public"), "AISEO-Crawler"));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/private/public/child"), "AISEO-Crawler"));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/files/report.pdf"), "AISEO-Crawler"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/files/report.pdf?download=1"), "AISEO-Crawler"));
        Assert.True(policy.IsAllowed(new Uri("https://example.com/equal"), "AISEO-Crawler"));
        Assert.False(policy.IsAllowed(new Uri("https://example.com/equal-more"), "AISEO-Crawler"));
    }

    [Fact]
    public void RobotsParserCollectsDistinctAbsoluteSitemapLocations()
    {
        const string robots = """
            User-agent: *
            Disallow: /private
            Sitemap: https://example.com/sitemap.xml
            Sitemap: https://example.com/sitemap.xml
            Sitemap: javascript:alert(1)
            Sitemap: https://other.example/sitemap.xml
            """;
        var policy = new RobotsTxtParser().Parse(robots);

        Assert.Equal(2, policy.SitemapUrls.Count);
        Assert.Contains(policy.SitemapUrls, uri => uri.AbsoluteUri == "https://example.com/sitemap.xml");
        Assert.Contains(policy.SitemapUrls, uri => uri.AbsoluteUri == "https://other.example/sitemap.xml");
    }

    [Fact]
    public void MalformedRobotsFileWithoutValidGroupsFailsClosed()
    {
        var policy = new RobotsTxtParser().Parse("Disallow: /\nnot-a-directive");

        Assert.Equal("malformed", policy.Status);
        Assert.False(policy.IsAllowed(new Uri("https://example.com/"), "AISEO-Crawler"));
    }

    [Fact]
    public void RobotsServiceCachesPolicyPerOrigin()
    {
        var factory = new RecordingHandlerFactory(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("User-agent: *\nDisallow: /private\n", Encoding.UTF8, "text/plain")
        });
        var client = CreateClient(factory);
        var service = new RobotsTxtService(client, new RobotsTxtParser());

        var first = service.GetPolicyAsync(new Uri("https://example.com/private/page")).GetAwaiter().GetResult();
        var second = service.GetPolicyAsync(new Uri("https://example.com/another-page")).GetAwaiter().GetResult();

        Assert.False(first.IsAllowed(new Uri("https://example.com/private/page"), "AISEO-Crawler"));
        Assert.Equal(first.Status, second.Status);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task MissingRobotsFileAllowsCrawlingButForbiddenFileFailsClosed()
    {
        var missingFactory = new RecordingHandlerFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.NotFound));
        var missingService = new RobotsTxtService(CreateClient(missingFactory), new RobotsTxtParser());

        var missingPolicy = await missingService.GetPolicyAsync(new Uri("https://example.com/"));

        Assert.Equal("unavailable", missingPolicy.Status);
        Assert.True(missingPolicy.IsAllowed(new Uri("https://example.com/private"), "AISEO-Crawler"));

        var forbiddenFactory = new RecordingHandlerFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.Forbidden));
        var forbiddenService = new RobotsTxtService(CreateClient(forbiddenFactory), new RobotsTxtParser());

        var forbiddenPolicy = await forbiddenService.GetPolicyAsync(new Uri("https://example.com/"));

        Assert.Equal("unavailable_error", forbiddenPolicy.Status);
        Assert.False(forbiddenPolicy.IsAllowed(new Uri("https://example.com/"), "AISEO-Crawler"));
    }

    [Fact]
    public void SitemapParserReadsUrlSetAndEnforcesEntryLimit()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <url><loc>https://example.com/one</loc></url>
              <url><loc>https://example.com/two</loc></url>
              <url><loc>https://example.com/three</loc></url>
            </urlset>
            """;

        var result = new SitemapXmlParser().Parse(xml, maximumEntries: 2);

        Assert.Equal(SitemapDocumentKind.UrlSet, result.Kind);
        Assert.Equal(2, result.Locations.Count);
        Assert.True(result.WasTruncated);
    }

    [Fact]
    public void SitemapParserReadsIndexAndDeduplicatesLocations()
    {
        const string xml = """
            <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
              <sitemap><loc>https://example.com/pages-1.xml</loc></sitemap>
              <sitemap><loc>https://example.com/pages-1.xml</loc></sitemap>
              <sitemap><loc>https://example.com/pages-2.xml</loc></sitemap>
            </sitemapindex>
            """;

        var result = new SitemapXmlParser().Parse(xml);

        Assert.Equal(SitemapDocumentKind.Index, result.Kind);
        Assert.Equal(2, result.Locations.Count);
        Assert.False(result.WasTruncated);
    }

    [Fact]
    public void SitemapParserRejectsMalformedXmlAndDtd()
    {
        var parser = new SitemapXmlParser();

        Assert.Throws<XmlException>(() => parser.Parse("<urlset><url>"));
        Assert.Throws<XmlException>(() => parser.Parse(
            "<!DOCTYPE urlset [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><urlset>&x;</urlset>"));
    }

    [Fact]
    public async Task SitemapDiscoveryFollowsIndexesAndRejectsDisallowedOrCrossOriginUrls()
    {
        const string index = """
            <sitemapindex>
              <sitemap><loc>https://example.com/nested.xml</loc></sitemap>
            </sitemapindex>
            """;
        const string urlSet = """
            <urlset>
              <url><loc>https://example.com/page-a</loc></url>
              <url><loc>https://example.com/blocked</loc></url>
              <url><loc>https://outside.example/external</loc></url>
            </urlset>
            """;

        var factory = new RecordingHandlerFactory(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/custom-index.xml" => XmlResponse(index),
                "/nested.xml" => XmlResponse(urlSet),
                "/sitemap.xml" or "/sitemap_index.xml" => new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });
        var policy = new RobotsTxtParser().Parse("""
            User-agent: *
            Disallow: /blocked
            Sitemap: https://example.com/custom-index.xml
            """);
        var service = new SitemapDiscoveryService(CreateClient(factory), new SitemapXmlParser());

        var result = await service.DiscoverAsync(
            new Uri("https://example.com/"), policy, "AISEO-Crawler");

        Assert.Equal(2, result.SitemapsFetched);
        var entry = Assert.Single(result.Urls);
        Assert.Equal("https://example.com/page-a", entry.Url.AbsoluteUri);
        Assert.Equal("https://example.com/nested.xml", entry.SitemapUri.AbsoluteUri);
        Assert.Equal(2, result.RejectedCount);

        var requestsAfterFirstDiscovery = factory.Created;
        var cached = await service.DiscoverAsync(
            new Uri("https://example.com/another"), policy, "AISEO-Crawler");
        Assert.Equal(requestsAfterFirstDiscovery, factory.Created);
        Assert.Single(cached.Urls);
    }

    [Fact]
    public async Task ResourceFetchAcceptsXmlAndCapturesXRobotsTagWithoutRelaxingSizeLimit()
    {
        var factory = new RecordingHandlerFactory(_ =>
        {
            var response = XmlResponse("<urlset />");
            response.Headers.Add("X-Robots-Tag", "noindex, nofollow");
            return response;
        });
        var client = CreateClient(factory);

        var result = await client.FetchResourceAsync("https://example.com/sitemap.xml");

        Assert.True(result.Success);
        Assert.Equal("application/xml", result.ContentType);
        Assert.Contains("noindex, nofollow", result.XRobotsTagValues);

        var smallLimit = await client.FetchResourceAsync(
            "https://example.com/sitemap.xml", maxResponseBytes: 4);

        Assert.False(smallLimit.Success);
        Assert.Equal("RESPONSE_TOO_LARGE", smallLimit.ErrorCode);
    }

    [Fact]
    public async Task ResourceFetchChecksRobotsPolicyBeforeFollowingRedirect()
    {
        var factory = new RecordingHandlerFactory(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/start")
            {
                return new HttpResponseMessage(HttpStatusCode.Redirect)
                {
                    Headers = { Location = new Uri("/private", UriKind.Relative) }
                };
            }

            return XmlResponse("<urlset />");
        });
        var client = CreateClient(factory);

        var result = await client.FetchResourceAsync(
            "https://example.com/start",
            targetPolicy: uri => uri.AbsolutePath != "/private");

        Assert.False(result.Success);
        Assert.Equal("ROBOTS_DISALLOWED", result.ErrorCode);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public void PageParserCombinesMetaAndAgentSpecificXRobotsDirectives()
    {
        const string html = """
            <html>
              <head>
                <meta name="robots" content="index, follow">
                <meta name="AISEO-Crawler" content="noindex">
                <meta name="googlebot" content="nofollow">
              </head>
              <body><a href="/next">Next</a></body>
            </html>
            """;

        var result = new HtmlPageParser().Parse(
            html,
            new Uri("https://example.com/"),
            HttpStatusCode.OK,
            new[] { "googlebot: nofollow", "AISEO-Crawler: nofollow" });

        Assert.True(result.IsNoIndex);
        Assert.True(result.IsNoFollow);
        Assert.Equal("noindex,nofollow", result.EffectiveRobots);
        Assert.Contains("noindex", result.RobotsDirectives);
        Assert.Contains("nofollow", result.RobotsDirectives);
        Assert.Contains("AISEO-Crawler: nofollow", result.XRobotsTag);
    }

    [Fact]
    public void RobotsDirectiveParserRetainsNonIndexingDirectives()
    {
        var result = RobotsDirectiveParser.Parse(
            new[] { "index, follow, noarchive, max-snippet:0" },
            Array.Empty<string>());

        Assert.Equal("index,follow,max-snippet:0,noarchive", result.EffectiveValue);
        Assert.False(result.NoIndex);
        Assert.False(result.NoFollow);
    }

    [Fact]
    public void CrawlAdmissionPolicyBlocksRobotsPathsAndPageLevelNofollowLinks()
    {
        var robotsPolicy = new RobotsTxtParser().Parse("""
            User-agent: *
            Disallow: /private
            """);
        var pageUri = new Uri("https://example.com/");
        var analysis = new HtmlPageParser().Parse("""
            <html><body>
              <a href="/public">Public</a>
              <a href="/private">Private</a>
              <a href="/also-public" rel="nofollow">NoFollow</a>
            </body></html>
            """, pageUri);

        Assert.False(CrawlAdmissionPolicy.EvaluatePage(
            new Uri("https://example.com/private"), robotsPolicy, "AISEO-Crawler").IsAllowed);

        var followable = CrawlAdmissionPolicy.GetFollowableLinks(
            analysis, pageUri, robotsPolicy, "AISEO-Crawler");
        var onlyLink = Assert.Single(followable);
        Assert.Equal("https://example.com/public", onlyLink.AbsoluteUri);

        var nofollowPage = analysis with { IsNoFollow = true };
        Assert.Empty(CrawlAdmissionPolicy.GetFollowableLinks(
            nofollowPage, pageUri, robotsPolicy, "AISEO-Crawler"));
    }

    private static HttpResponseMessage XmlResponse(string xml) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(xml, Encoding.UTF8, "application/xml")
        };

    private static SafeCrawlerHttpClient CreateClient(RecordingHandlerFactory factory) =>
        new(
            new CrawlTargetValidator(new FakeDnsResolver(IPAddress.Parse("93.184.216.34"))),
            factory);

    private sealed class FakeDnsResolver(params IPAddress[] addresses) : IDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(addresses);
    }

    private sealed class RecordingHandlerFactory(
        Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : IPinnedHttpMessageHandlerFactory
    {
        public int Created { get; private set; }

        public HttpMessageHandler Create(Uri target, IReadOnlyList<IPAddress> validatedAddresses)
        {
            Created++;
            return new StubHandler(responseFactory);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }
}
