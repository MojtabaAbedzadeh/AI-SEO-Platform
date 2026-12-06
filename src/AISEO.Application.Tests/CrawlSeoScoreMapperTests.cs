using System.Net;
using AISEO.Application.SeoScoring.Models;
using AISEO.Application.SeoScoring.Services;
using AISEO.Crawler.Parsing;
using AISEO.Worker;
using Xunit;

namespace AISEO.Application.Tests;

public sealed class CrawlSeoScoreMapperTests
{
    [Fact]
    public void MapsCrawlerAnalysisAndProducesExpectedVersionedScore()
    {
        var description = new string('d', 100);
        var html = $"""
            <!doctype html>
            <html lang="en">
              <head>
                <title>A complete guide to technical SEO checks</title>
                <meta name="description" content="{description}">
                <meta name="robots" content="index,follow">
                <link rel="canonical" href="https://example.com/">
                <meta property="og:title" content="Example Open Graph title">
              </head>
              <body>
                <h1>Main topic</h1>
                <h2>Supporting details</h2>
                <img src="/hero.jpg" alt="Descriptive hero image">
                <a href="/about">About</a>
                <a href="https://external.example/resource">External resource</a>
              </body>
            </html>
            """;

        var analysis = new HtmlPageParser().Parse(
            html,
            new Uri("https://example.com/"),
            HttpStatusCode.OK);

        var input = CrawlSeoScoreMapper.FromAnalysis(analysis);
        var result = SeoScoringService.CreateDefault().Score(input);

        Assert.Equal(200, input.StatusCode);
        Assert.Equal("A complete guide to technical SEO checks", input.Title);
        Assert.Equal("Example Open Graph title", input.OpenGraphTitle);
        Assert.Equal(2, input.Headings!.Count);
        Assert.Equal(2, input.Links!.Count);
        Assert.Single(input.Images!);
        Assert.Equal(100m, result.OverallScore);
        Assert.Equal(70, result.CoveragePercent);
        Assert.Equal("1.2.0", result.ScoringVersion);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, SeoIssueSeverity.High)]
    [InlineData(HttpStatusCode.Gone, SeoIssueSeverity.High)]
    [InlineData(HttpStatusCode.InternalServerError, SeoIssueSeverity.Critical)]
    public void PreservesAndScoresNonSuccessHttpStatusCodes(
        HttpStatusCode statusCode,
        SeoIssueSeverity expectedSeverity)
    {
        const string html = """
            <html>
              <head><title>Server response</title></head>
              <body><main><h1>Response body</h1><p>The server returned an HTML error page.</p></main></body>
            </html>
            """;

        var analysis = new HtmlPageParser().Parse(
            html,
            new Uri("https://example.com/missing"),
            statusCode);

        var input = CrawlSeoScoreMapper.FromAnalysis(analysis);
        var result = SeoScoringService.CreateDefault().Score(input);
        var httpIssue = Assert.Single(result.Issues.Where(issue => issue.Code == "HTTP_STATUS"));

        Assert.Equal((int)statusCode, input.StatusCode);
        Assert.Equal(expectedSeverity, httpIssue.Severity);
        Assert.Contains(((int)statusCode).ToString(), httpIssue.Message);
    }

    [Fact]
    public void MapsMainContentMetricsFromCrawlerAnalysis()
    {
        const string repeatedParagraph = "This is a repeated paragraph with enough words to trigger the same page duplicate paragraph diagnostic.";
        var html = $"""
            <html><body>
              <main>
                <p>{repeatedParagraph}</p>
                <p>{repeatedParagraph}</p>
              </main>
            </body></html>
            """;

        var analysis = new HtmlPageParser().Parse(
            html,
            new Uri("https://example.com/content"));

        var input = CrawlSeoScoreMapper.FromAnalysis(analysis);

        Assert.Equal(32, input.MainContentWordCount);
        Assert.Equal(2, input.MainContentParagraphCount);
        Assert.Equal(1, input.RepeatedMainContentParagraphCount);
    }

    [Fact]
    public void MapsMainContentReadabilityMetricsFromCrawlerAnalysis()
    {
        const string html = """
            <html><body>
              <main>
                <p>A short sentence. This sentence contains enough words to exceed the configured twenty five word readability threshold for a long sentence in the main content area on this example page today.</p>
              </main>
            </body></html>
            """;

        var analysis = new HtmlPageParser().Parse(
            html,
            new Uri("https://example.com/content"));

        var input = CrawlSeoScoreMapper.FromAnalysis(analysis);

        Assert.Equal(2, input.MainContentSentenceCount);
        Assert.Equal(1, input.MainContentLongSentenceCount);
        Assert.Equal(15.5m, input.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void MapperRejectsNullCrawlerAnalysis()
    {
        Assert.Throws<ArgumentNullException>(
            () => CrawlSeoScoreMapper.FromAnalysis(null!));
    }
}
