using AISEO.Crawler.Parsing;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class HtmlStructuredDataTests
{
    private readonly HtmlPageParser _parser = new();

    [Fact]
    public void ExtractsOpenGraphAndTwitterCardMetadata()
    {
        const string html = """
            <html><head>
              <meta property="og:title" content="OG Title">
              <meta property="og:description" content="OG Description">
              <meta property="og:image" content="/social/cover.jpg">
              <meta name="twitter:title" content="Twitter Title">
              <meta name="twitter:description" content="Twitter Description">
              <meta name="twitter:image" content="https://cdn.example/card.png">
            </head><body></body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com/article"));

        Assert.Equal("OG Title", result.OpenGraphTitle);
        Assert.Equal("OG Description", result.OpenGraphDescription);
        Assert.Equal("https://example.com/social/cover.jpg", result.OpenGraphImage);
        Assert.Equal("Twitter Title", result.TwitterTitle);
        Assert.Equal("Twitter Description", result.TwitterDescription);
        Assert.Equal("https://cdn.example/card.png", result.TwitterImage);
    }

    [Fact]
    public void ExtractsAlternateLanguageLinksAndResolvesRelativeUrls()
    {
        const string html = """
            <html><head>
              <link rel="alternate" hreflang="en" href="/en/page">
              <link rel="alternate" hreflang="fa-IR" href="https://fa.example/page">
              <link rel="alternate" hreflang="en" href="/en/page#top">
              <link rel="canonical" href="/canonical">
            </head><body></body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com/fa/page"));

        Assert.Equal(2, result.AlternateLanguages.Count);
        Assert.Contains(result.AlternateLanguages, x => x.Language == "en" && x.Url == "https://example.com/en/page");
        Assert.Contains(result.AlternateLanguages, x => x.Language == "fa-IR" && x.Url == "https://fa.example/page");
    }

    [Fact]
    public void ExtractsJsonLdTypesFromObjectArrayAndGraph()
    {
        const string html = """
            <html><head>
              <script type="application/ld+json">
                {
                  "@context": "https://schema.org",
                  "@type": "Organization",
                  "@graph": [
                    { "@type": "WebSite" },
                    { "@type": ["WebPage", "Article"] }
                  ]
                }
              </script>
              <script type="application/ld+json">[{"@type":"Product"},{"@type":"Offer"}]</script>
            </head><body></body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(2, result.StructuredData.Count);
        var types = result.StructuredData.SelectMany(x => x.Types).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Organization", types);
        Assert.Contains("WebSite", types);
        Assert.Contains("WebPage", types);
        Assert.Contains("Article", types);
        Assert.Contains("Product", types);
        Assert.Contains("Offer", types);
    }

    [Fact]
    public void IgnoresInvalidJsonLdWithoutFailingWholePageParse()
    {
        const string html = """
            <html><head>
              <script type="application/ld+json">{ invalid json }</script>
              <meta property="og:title" content="Still parsed">
            </head><body><h1>Page</h1></body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Empty(result.StructuredData);
        Assert.Equal("Still parsed", result.OpenGraphTitle);
        Assert.Equal(1, result.H1Count);
    }

    [Fact]
    public void IgnoresEmptySocialMetadataAndInvalidAlternateUrls()
    {
        const string html = """
            <html><head>
              <meta property="og:title" content=" ">
              <meta property="og:image" content="javascript:alert(1)">
              <link rel="alternate" hreflang=" " href="/page">
              <link rel="alternate" hreflang="fr" href="javascript:alert(1)">
            </head><body></body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(string.Empty, result.OpenGraphTitle);
        Assert.Equal(string.Empty, result.OpenGraphImage);
        Assert.Empty(result.AlternateLanguages);
    }
}
