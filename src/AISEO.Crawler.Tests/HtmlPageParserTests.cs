using System.Net;
using AISEO.Crawler.Parsing;
using Xunit;

namespace AISEO.Crawler.Tests;

public sealed class HtmlPageParserTests
{
    private readonly HtmlPageParser _parser = new();

    [Fact]
    public void ExtractsTitleDescriptionCanonicalRobotsAndLanguage()
    {
        const string html = """
            <!doctype html>
            <html lang="fa-IR">
              <head>
                <title>  راهنمای سئو   سایت </title>
                <meta name="description" content="توضیحات صفحه">
                <meta name="robots" content="index,follow">
                <link rel="canonical" href="/guide/seo">
              </head>
              <body><p>متن صفحه</p></body>
            </html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com/blog/page"), HttpStatusCode.OK);

        Assert.Equal("راهنمای سئو سایت", result.Title);
        Assert.Equal("توضیحات صفحه", result.MetaDescription);
        Assert.Equal("https://example.com/guide/seo", result.CanonicalUrl);
        Assert.Equal("index,follow", result.Robots);
        Assert.Equal("fa-IR", result.Language);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
    }

    [Fact]
    public void ExtractsHeadingHierarchyAndCountsH1H2()
    {
        const string html = """
            <html><body>
              <h1>عنوان اصلی</h1>
              <h2>بخش اول</h2>
              <h2>بخش دوم</h2>
              <h3>زیر بخش</h3>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(1, result.H1Count);
        Assert.Equal(2, result.H2Count);
        Assert.Equal(new[] { "H1", "H2", "H2", "H3" }, result.Headings.Select(x => x.Level));
    }

    [Fact]
    public void ResolvesRelativeLinksAndClassifiesInternalExternalAndNofollow()
    {
        const string html = """
            <html><body>
              <a href="/about">درباره ما</a>
              <a href="https://other.example/page" rel="nofollow sponsored">خارجی</a>
              <a href="#section">پرش</a>
              <a href="mailto:test@example.com">ایمیل</a>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com/blog/"));

        Assert.Equal(2, result.Links.Count);
        Assert.Equal(1, result.InternalLinkCount);
        Assert.Equal(1, result.ExternalLinkCount);
        Assert.Contains(result.Links, x => x.Url == "https://example.com/about" && x.IsInternal);
        Assert.Contains(result.Links, x => x.IsNoFollow && !x.IsInternal);
    }

    [Fact]
    public void ResolvesImageSourcesAndCountsMissingAlt()
    {
        const string html = """
            <html><body>
              <img src="/img/logo.png" alt="لوگو">
              <img data-src="https://cdn.example/photo.jpg" alt="">
              <img src="/img/no-alt.png">
              <img src="data:image/png;base64,abc" alt="inline">
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com/"));

        Assert.Equal(3, result.Images.Count);
        Assert.Equal(2, result.ImagesMissingAltCount);
        Assert.Contains(result.Images, x => x.Url == "https://cdn.example/photo.jpg");
    }

    [Fact]
    public void CountsVisibleWordsWithoutScriptAndStyleContent()
    {
        const string html = """
            <html><body>
              <h1>Hello world</h1>
              <p>This is visible text.</p>
              <script>secret fake words</script>
              <style>.hidden { color: red; }</style>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(6, result.WordCount);
    }

    [Fact]
    public void ExtractsMainContentMetricsAndIgnoresBoilerplateAndShortRepeatedSnippets()
    {
        const string repeatedParagraph = "This is a repeated paragraph with enough words to qualify for duplicate content diagnostics.";
        const string uniqueParagraph = "This unique paragraph contains enough descriptive words to be counted as another main content paragraph.";
        var html = $"""
            <html><body>
              <nav><p>Global navigation text should not be part of main content metrics.</p></nav>
              <main>
                <h1>Main content heading</h1>
                <nav><p>Breadcrumb navigation should be excluded from main content metrics.</p></nav>
                <p>{repeatedParagraph}</p>
                <p>{repeatedParagraph}</p>
                <p>{uniqueParagraph}</p>
                <p>Buy now</p>
                <p>Buy now</p>
              </main>
              <footer><p>Footer text should not be part of main content metrics.</p></footer>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.True(result.MainContentWordCount.HasValue);
        Assert.True(result.MainContentWordCount.Value > 0);
        Assert.True(result.WordCount > result.MainContentWordCount.Value);
        Assert.Equal(5, result.MainContentParagraphCount);
        Assert.Equal(1, result.RepeatedMainContentParagraphCount);
    }

    [Fact]
    public void ExtractsSentenceReadabilityMetricsAndFlagsLongSentences()
    {
        const string longSentence = "This sentence contains enough words to exceed the configured twenty five word readability threshold for a long sentence in the main content area on this example page today.";
        const string html = $"""
            <html><body>
              <main>
                <p>A short sentence.</p>
                <p>{longSentence}</p>
              </main>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(2, result.MainContentSentenceCount);
        Assert.Equal(1, result.MainContentLongSentenceCount);
        Assert.Equal(15.5m, result.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void CountsSentencesFollowedByClosingQuotationMarks()
    {
        const string html = """
            <html><body>
              <main><p>She said, “This is the first sentence.” This is the second sentence.</p></main>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(2, result.MainContentSentenceCount);
        Assert.Equal(0, result.MainContentLongSentenceCount);
        Assert.Equal(6m, result.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void CountsPersianSentenceTerminators()
    {
        const string html = """
            <html lang="fa"><body>
              <main><p>این یک جمله کوتاه است. این جمله دوم است؟</p></main>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(2, result.MainContentSentenceCount);
        Assert.Equal(0, result.MainContentLongSentenceCount);
        Assert.Equal(4.5m, result.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void IncludesRootTextHeadingsListItemsAndBlockquotesWhenParagraphsExist()
    {
        const string html = """
            <html><body>
              <main>
                Introductory sentence.
                <h2>Section heading.</h2>
                <p>Paragraph sentence.</p>
                <ul>
                  <li>First list item sentence.</li>
                  <li>Second list item sentence.</li>
                </ul>
                <blockquote><p>Quoted sentence.</p></blockquote>
              </main>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(6, result.MainContentSentenceCount);
        Assert.Equal(0, result.MainContentLongSentenceCount);
        Assert.Equal(2.7m, result.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void PreservesWordsSplitByInlineElementsWhenExtractingSentenceMetrics()
    {
        const string html = """
            <html><body>
              <main><p>inter<strong>national</strong>ization matters.</p></main>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(2, result.MainContentWordCount);
        Assert.Equal(1, result.MainContentSentenceCount);
        Assert.Equal(2m, result.MainContentAverageWordsPerSentence);
    }

    [Fact]
    public void FallsBackToBodyWhenNoMainLandmarkExists()
    {
        const string html = """
            <html><body>
              <nav><p>Navigation should be excluded.</p></nav>
              <p>The body contains readable content for this page.</p>
              <footer><p>Footer should be excluded.</p></footer>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal(8, result.MainContentWordCount);
        Assert.Equal(1, result.MainContentParagraphCount);
        Assert.Equal(0, result.RepeatedMainContentParagraphCount);
    }

    [Fact]
    public void DeduplicatesLinksAndImagesAfterUrlNormalization()
    {
        const string html = """
            <html><body>
              <a href="/a#one">A1</a>
              <a href="/a#two">A2</a>
              <img src="/i.png#one" alt="one">
              <img src="/i.png#two" alt="two">
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Single(result.Links);
        Assert.Single(result.Images);
    }

    [Fact]
    public void IgnoresUnsupportedSchemesAndEmptySources()
    {
        const string html = """
            <html><body>
              <a href="javascript:void(0)">JS</a>
              <a href="tel:+100000000">Call</a>
              <img src="">
              <img>
            </body></html>
            """;

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Empty(result.Links);
        Assert.Empty(result.Images);
    }

    [Fact]
    public void RejectsNonHttpPageUri()
    {
        Assert.Throws<ArgumentException>(() =>
            _parser.Parse("<html></html>", new Uri("file:///tmp/page.html")));
    }

    [Fact]
    public void HandlesMalformedHtmlWithoutThrowing()
    {
        const string html = "<html><head><title>Broken</title></head><body><h1>Title<p>Paragraph";

        var result = _parser.Parse(html, new Uri("https://example.com"));

        Assert.Equal("Broken", result.Title);
        Assert.Equal(1, result.H1Count);
    }

    [Fact]
    public void ReturnsEmptyValuesForMissingMetadata()
    {
        var result = _parser.Parse("<html><body>Only content</body></html>", new Uri("https://example.com"));

        Assert.Equal(string.Empty, result.Title);
        Assert.Equal(string.Empty, result.MetaDescription);
        Assert.Equal(string.Empty, result.CanonicalUrl);
        Assert.Empty(result.Headings);
    }
}
