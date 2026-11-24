using AISEO.Crawler.Frontier;
using AISEO.Crawler.Parsing;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class CrawlFrontierTests
{
    [Fact]
    public void EnqueuesStartUrlAtDepthZero()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));

        Assert.True(frontier.TryDequeue(out var item));
        Assert.Equal("https://example.com/", item!.Url.AbsoluteUri);
        Assert.Equal(0, item.Depth);
        Assert.Null(item.DiscoveredFrom);
    }

    [Fact]
    public void AcceptsOnlySameOriginHttpLinks()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));
        var links = new[]
        {
            Link("https://example.com/about", true),
            Link("https://sub.example.com/page", false),
            Link("https://outside.example/page", false),
            Link("javascript:alert(1)", false)
        };

        Assert.Equal(1, frontier.EnqueueDiscovered(new Uri("https://example.com/"), links, 0));
        Assert.Equal(2, frontier.GetSnapshot().DiscoveredCount);
    }

    [Fact]
    public void DeduplicatesUrlsIgnoringFragmentsAndDefaultPorts()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));
        var links = new[]
        {
            Link("https://example.com:443/page#one", true),
            Link("https://example.com/page#two", true)
        };

        Assert.Equal(1, frontier.EnqueueDiscovered(new Uri("https://example.com/"), links, 0));
    }

    [Fact]
    public void PreservesQueryStringsAsDistinctPages()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));
        var links = new[]
        {
            Link("https://example.com/search?q=one", true),
            Link("https://example.com/search?q=two", true)
        };

        Assert.Equal(2, frontier.EnqueueDiscovered(new Uri("https://example.com/"), links, 0));
    }

    [Fact]
    public void EnforcesMaximumDepth()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"),
            new CrawlFrontierOptions { MaxDepth = 1 });

        Assert.Equal(1, frontier.EnqueueDiscovered(
            new Uri("https://example.com/"),
            new[] { Link("https://example.com/level-1", true) }, 0));

        Assert.Equal(0, frontier.EnqueueDiscovered(
            new Uri("https://example.com/level-1"),
            new[] { Link("https://example.com/level-2", true) }, 1));
    }

    [Fact]
    public void EnforcesMaximumUniquePages()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"),
            new CrawlFrontierOptions { MaxPages = 2 });

        var added = frontier.EnqueueDiscovered(new Uri("https://example.com/"),
            new[]
            {
                Link("https://example.com/a", true),
                Link("https://example.com/b", true)
            }, 0);

        Assert.Equal(1, added);
        Assert.True(frontier.GetSnapshot().IsAtCapacity);
        Assert.Equal(2, frontier.GetSnapshot().DiscoveredCount);
    }

    [Fact]
    public void SkipsNofollowByDefaultAndCanIncludeWhenConfigured()
    {
        var excluded = new CrawlFrontier(new Uri("https://example.com"));
        Assert.Equal(0, excluded.EnqueueDiscovered(new Uri("https://example.com/"),
            new[] { Link("https://example.com/no-follow", true, true) }, 0));

        var included = new CrawlFrontier(new Uri("https://example.com"),
            new CrawlFrontierOptions { IncludeNofollowLinks = true });
        Assert.Equal(1, included.EnqueueDiscovered(new Uri("https://example.com/"),
            new[] { Link("https://example.com/no-follow", true, true) }, 0));
    }

    [Fact]
    public void DequeuesBreadthFirstAndPreservesDiscoveryOrderAtSameDepth()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));
        frontier.TryDequeue(out _);
        frontier.EnqueueDiscovered(new Uri("https://example.com/"),
            new[]
            {
                Link("https://example.com/a", true),
                Link("https://example.com/b", true)
            }, 0);

        Assert.True(frontier.TryDequeue(out var first));
        Assert.True(frontier.TryDequeue(out var second));
        Assert.Equal("https://example.com/a", first!.Url.AbsoluteUri.TrimEnd('/'));
        Assert.Equal("https://example.com/b", second!.Url.AbsoluteUri.TrimEnd('/'));
        Assert.Equal(1, first.Depth);
        Assert.Equal(1, second.Depth);
    }

    [Fact]
    public void RejectsForeignSourcePage()
    {
        var frontier = new CrawlFrontier(new Uri("https://example.com"));

        Assert.Equal(0, frontier.EnqueueDiscovered(new Uri("https://attacker.example/"),
            new[] { Link("https://example.com/ok", true) }, 0));
    }

    [Theory]
    [InlineData("file:///tmp/page")]
    [InlineData("ftp://example.com/page")]
    [InlineData("https://user:password@example.com/")]
    public void RejectsInvalidStartUrl(string url)
    {
        Assert.Throws<ArgumentException>(() => new CrawlFrontier(new Uri(url)));
    }

    private static SeoLink Link(string url, bool internalLink, bool nofollow = false) =>
        new(url, "link", nofollow ? "nofollow" : string.Empty, internalLink, nofollow);
}
