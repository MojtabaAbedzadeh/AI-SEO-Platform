using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using AISEO.Crawler.Robots;

namespace AISEO.Crawler.Parsing;

public sealed record SeoHeading(string Level, string Text);
public sealed record SeoLink(string Url, string Text, string Rel, bool IsInternal, bool IsNoFollow);
public sealed record SeoImage(string Url, string Alt, bool HasAltAttribute);
public sealed record SeoAlternateLanguage(string Language, string Url);
public sealed record SeoStructuredData(string Json, IReadOnlyList<string> Types);

public sealed record HtmlPageAnalysis(
    string RequestedUrl,
    string Title,
    string MetaDescription,
    string CanonicalUrl,
    string Robots,
    string Language,
    HttpStatusCode? StatusCode,
    IReadOnlyList<SeoHeading> Headings,
    IReadOnlyList<SeoLink> Links,
    IReadOnlyList<SeoImage> Images,
    int WordCount,
    int InternalLinkCount,
    int ExternalLinkCount,
    int ImagesMissingAltCount,
    int H1Count,
    int H2Count,
    string OpenGraphTitle,
    string OpenGraphDescription,
    string OpenGraphImage,
    string TwitterTitle,
    string TwitterDescription,
    string TwitterImage,
    IReadOnlyList<SeoAlternateLanguage> AlternateLanguages,
    IReadOnlyList<SeoStructuredData> StructuredData)
{
    // Nullable to preserve compatibility with analysis JSON produced by older crawler versions.
    public int? MainContentWordCount { get; init; }
    public int? MainContentParagraphCount { get; init; }
    public int? RepeatedMainContentParagraphCount { get; init; }
    public int? MainContentSentenceCount { get; init; }
    public int? MainContentLongSentenceCount { get; init; }
    public decimal? MainContentAverageWordsPerSentence { get; init; }
    public string XRobotsTag { get; init; } = string.Empty;
    public string EffectiveRobots { get; init; } = string.Empty;
    public IReadOnlyList<string> RobotsDirectives { get; init; } = Array.Empty<string>();
    public bool IsNoIndex { get; init; }
    public bool IsNoFollow { get; init; }
    public bool RobotsAllowed { get; init; } = true;
    public string RobotsPolicyStatus { get; init; } = "unknown";
    public string RobotsDecision { get; init; } = "not_evaluated";
    public string DiscoverySource { get; init; } = "seed";
}

/// <summary>Extracts deterministic on-page SEO signals. Does not fetch URLs or follow links.</summary>
public sealed class HtmlPageParser
{
    private const int LongSentenceWordThreshold = 25;
    private const string SentenceBlockSelector =
        "div,section,article,p,h1,h2,h3,h4,h5,h6,li,blockquote,pre,td,th,dt,dd,figcaption,summary,caption,address";

    private static readonly HashSet<string> SentenceBlockElementNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "div", "section", "article", "p",
            "h1", "h2", "h3", "h4", "h5", "h6",
            "li", "blockquote", "pre", "td", "th",
            "dt", "dd", "figcaption", "summary", "caption", "address"
        };

    private static readonly Regex SentenceBoundaryRegex = new(
        @"(?<=[.!?؟۔])[\p{Pe}\p{Pf}""']*\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly HtmlParser _parser = new();

    public HtmlPageAnalysis Parse(
        string html,
        Uri pageUri,
        HttpStatusCode? statusCode = null,
        IEnumerable<string>? xRobotsTagValues = null,
        string userAgent = "AISEO-Crawler")
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(pageUri);

        if (!pageUri.IsAbsoluteUri ||
            (pageUri.Scheme != Uri.UriSchemeHttp && pageUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("The page URI must be an absolute HTTP or HTTPS URL.", nameof(pageUri));

        var document = _parser.ParseDocument(html);
        var title = Normalize(document.QuerySelector("title")?.TextContent);
        var description = Normalize(document.QuerySelector("meta[name='description' i]")?.GetAttribute("content"));
        var metaRobotsValues = document.QuerySelectorAll("meta[name][content]")
            .Where(element =>
            {
                var name = Normalize(element.GetAttribute("name"));
                return name.Length > 0 &&
                       (name.Equals("robots", StringComparison.OrdinalIgnoreCase) ||
                        userAgent.Contains(name, StringComparison.OrdinalIgnoreCase));
            })
            .Select(element => Normalize(element.GetAttribute("content")))
            .Where(value => value.Length > 0)
            .ToArray();
        var robots = string.Join(", ", metaRobotsValues);
        var xRobotsValues = (xRobotsTagValues ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .ToArray();
        var directives = RobotsDirectiveParser.Parse(metaRobotsValues, xRobotsValues, userAgent);
        var language = Normalize(document.DocumentElement?.GetAttribute("lang"));
        var canonicalUrl = ResolveUrl(pageUri, document.QuerySelector("link[rel~='canonical' i]")?.GetAttribute("href")) ?? string.Empty;

        var openGraphTitle = GetMetaContent(document, "property", "og:title");
        var openGraphDescription = GetMetaContent(document, "property", "og:description");
        var openGraphImage = ResolveUrl(pageUri, GetMetaContent(document, "property", "og:image")) ?? string.Empty;
        var twitterTitle = GetMetaContent(document, "name", "twitter:title");
        var twitterDescription = GetMetaContent(document, "name", "twitter:description");
        var twitterImage = ResolveUrl(pageUri, GetMetaContent(document, "name", "twitter:image")) ?? string.Empty;

        var alternateLanguages = document.QuerySelectorAll("link[rel~='alternate' i][hreflang][href]")
            .Select(element =>
            {
                var url = ResolveUrl(pageUri, element.GetAttribute("href"));
                var lang = Normalize(element.GetAttribute("hreflang"));
                return url is not null && lang.Length > 0 ? new SeoAlternateLanguage(lang, url) : null;
            })
            .Where(item => item is not null)
            .Cast<SeoAlternateLanguage>()
            .DistinctBy(item => $"{item.Language}|{item.Url}", StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var structuredData = document.QuerySelectorAll("script[type='application/ld+json' i]")
            .Select(element => ParseJsonLd(element.TextContent))
            .Where(item => item is not null)
            .Cast<SeoStructuredData>()
            .ToArray();

        var headings = document.QuerySelectorAll("h1,h2,h3,h4,h5,h6")
            .Select(element => new SeoHeading(element.LocalName.ToUpperInvariant(), Normalize(element.TextContent)))
            .ToArray();

        var links = document.QuerySelectorAll("a[href]")
            .Select(element => CreateLink(pageUri, element))
            .Where(link => link is not null)
            .Cast<SeoLink>()
            .DistinctBy(link => link.Url, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var images = document.QuerySelectorAll("img")
            .Select(element => CreateImage(pageUri, element))
            .Where(image => image is not null)
            .Cast<SeoImage>()
            .DistinctBy(image => image.Url, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var visibleText = string.Join(" ", document.Body?
            .QuerySelectorAll("*")
            .Where(element => element.LocalName is not ("script" or "style" or "noscript" or "template" or "svg"))
            .Select(element => element.Children.Length == 0 ? element.TextContent : string.Empty)
            ?? Array.Empty<string>());

        var wordCount = CountWords(Normalize(visibleText));
        var mainContentRoot = document.QuerySelector("main")
            ?? document.QuerySelector("article")
            ?? document.QuerySelector("[role='main']")
            ?? document.Body;
        var mainContentMetrics = ExtractMainContentMetrics(mainContentRoot);
        var internalCount = links.Count(link => link.IsInternal);

        return new HtmlPageAnalysis(
            pageUri.AbsoluteUri, title, description, canonicalUrl, robots, language, statusCode,
            headings, links, images, wordCount, internalCount, links.Length - internalCount,
            images.Count(image => !image.HasAltAttribute || string.IsNullOrWhiteSpace(image.Alt)),
            headings.Count(heading => heading.Level == "H1"),
            headings.Count(heading => heading.Level == "H2"),
            openGraphTitle, openGraphDescription, openGraphImage,
            twitterTitle, twitterDescription, twitterImage,
            alternateLanguages, structuredData)
        {
            MainContentWordCount = mainContentMetrics.WordCount,
            MainContentParagraphCount = mainContentMetrics.ParagraphCount,
            RepeatedMainContentParagraphCount = mainContentMetrics.RepeatedParagraphCount,
            MainContentSentenceCount = mainContentMetrics.SentenceCount,
            MainContentLongSentenceCount = mainContentMetrics.LongSentenceCount,
            MainContentAverageWordsPerSentence = mainContentMetrics.AverageWordsPerSentence,
            XRobotsTag = string.Join(", ", xRobotsValues),
            EffectiveRobots = directives.EffectiveValue,
            RobotsDirectives = directives.Directives,
            IsNoIndex = directives.NoIndex,
            IsNoFollow = directives.NoFollow
        };
    }

    private static MainContentMetrics ExtractMainContentMetrics(IElement? contentRoot)
    {
        if (contentRoot is null)
            return new MainContentMetrics(0, 0, 0, 0, 0, 0m);

        var clone = contentRoot.Clone(true) as IElement;
        if (clone is null)
        {
            var fallbackText = Normalize(contentRoot.TextContent);
            var fallbackSentenceWordCounts = GetSentenceWordCounts(new[] { fallbackText });
            return CreateMainContentMetrics(
                CountWords(fallbackText),
                0,
                0,
                fallbackSentenceWordCounts);
        }

        foreach (var excluded in clone.QuerySelectorAll(
            "script,style,noscript,template,svg,nav,footer,aside,form").ToArray())
        {
            excluded.Remove();
        }

        var paragraphs = clone.QuerySelectorAll("p")
            .Select(element => Normalize(element.TextContent))
            .Where(text => text.Length > 0)
            .ToArray();

        // Ignore short repeated snippets such as labels and calls to action.
        const int minimumWordsForRepeatedParagraph = 8;
        var repeatedParagraphCount = paragraphs
            .Where(text => CountWords(text) >= minimumWordsForRepeatedParagraph)
            .GroupBy(text => text, StringComparer.OrdinalIgnoreCase)
            .Sum(group => group.Count() - 1);

        // Partition text at semantic block boundaries so headings, list items,
        // quotations and table cells are included without counting nested text twice.
        var sentenceTextBlocks = new List<string>();
        var rootText = ExtractOwnTextBlock(clone);
        if (rootText.Length > 0)
            sentenceTextBlocks.Add(rootText);

        foreach (var block in clone.QuerySelectorAll(SentenceBlockSelector))
        {
            var blockText = ExtractOwnTextBlock(block);
            if (blockText.Length > 0)
                sentenceTextBlocks.Add(blockText);
        }

        if (sentenceTextBlocks.Count == 0)
            sentenceTextBlocks.Add(Normalize(clone.TextContent));

        var sentenceWordCounts = GetSentenceWordCounts(sentenceTextBlocks);

        return CreateMainContentMetrics(
            CountWords(Normalize(clone.TextContent)),
            paragraphs.Length,
            repeatedParagraphCount,
            sentenceWordCounts);
    }

    private static MainContentMetrics CreateMainContentMetrics(
        int wordCount,
        int paragraphCount,
        int repeatedParagraphCount,
        int[] sentenceWordCounts)
    {
        var sentenceCount = sentenceWordCounts.Length;
        var longSentenceCount = sentenceWordCounts.Count(
            count => count > LongSentenceWordThreshold);
        var averageWordsPerSentence = sentenceCount == 0
            ? 0m
            : Math.Round(
                (decimal)sentenceWordCounts.Sum() / sentenceCount,
                1,
                MidpointRounding.AwayFromZero);

        return new MainContentMetrics(
            wordCount,
            paragraphCount,
            repeatedParagraphCount,
            sentenceCount,
            longSentenceCount,
            averageWordsPerSentence);
    }

    private static string ExtractOwnTextBlock(IElement element)
    {
        var textParts = new List<string>();
        foreach (var child in element.ChildNodes)
            AppendTextOutsideNestedBlocks(child, textParts);

        return Normalize(string.Concat(textParts));
    }

    private static void AppendTextOutsideNestedBlocks(INode node, ICollection<string> textParts)
    {
        if (node.NodeType == NodeType.Text)
        {
            textParts.Add(node.TextContent);
            return;
        }

        if (node is IElement element &&
            SentenceBlockElementNames.Contains(element.LocalName))
        {
            return;
        }

        foreach (var child in node.ChildNodes)
            AppendTextOutsideNestedBlocks(child, textParts);
    }

    private static int[] GetSentenceWordCounts(IEnumerable<string> textBlocks)
    {
        return textBlocks
            .SelectMany(text => SentenceBoundaryRegex.Split(Normalize(text)))
            .Select(Normalize)
            .Where(sentence => sentence.Length > 0)
            .Select(CountWords)
            .Where(count => count > 0)
            .ToArray();
    }

    private sealed record MainContentMetrics(
        int WordCount,
        int ParagraphCount,
        int RepeatedParagraphCount,
        int SentenceCount,
        int LongSentenceCount,
        decimal AverageWordsPerSentence);

    private static string GetMetaContent(IDocument document, string attribute, string name) =>
        Normalize(document.QuerySelector($"meta[{attribute}='{name}' i]")?.GetAttribute("content"));

    private static SeoStructuredData? ParseJsonLd(string? source)
    {
        var json = source?.Trim();
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectTypes(document.RootElement, types);
            return new SeoStructuredData(json, types.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void CollectTypes(JsonElement element, ISet<string> types)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CollectTypes(item, types);
            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
            return;

        if (element.TryGetProperty("@type", out var type))
        {
            if (type.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(type.GetString()))
                types.Add(type.GetString()!);
            else if (type.ValueKind == JsonValueKind.Array)
                foreach (var item in type.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        types.Add(item.GetString()!);
        }

        if (element.TryGetProperty("@graph", out var graph))
            CollectTypes(graph, types);
    }

    private static SeoLink? CreateLink(Uri pageUri, IElement element)
    {
        var resolved = ResolveUrl(pageUri, element.GetAttribute("href"));
        if (resolved is null)
            return null;

        var rel = Normalize(element.GetAttribute("rel"));
        return new SeoLink(resolved, Normalize(element.TextContent), rel,
            IsSameOrigin(pageUri, new Uri(resolved)),
            rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nofollow", StringComparer.OrdinalIgnoreCase));
    }

    private static SeoImage? CreateImage(Uri pageUri, IElement element)
    {
        var source = element.GetAttribute("src");
        if (string.IsNullOrWhiteSpace(source))
            source = element.GetAttribute("data-src");

        var resolved = ResolveUrl(pageUri, source);
        if (resolved is null)
            return null;

        return new SeoImage(resolved, Normalize(element.GetAttribute("alt")), element.HasAttribute("alt"));
    }

    private static string? ResolveUrl(Uri baseUri, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        var value = candidate.Trim();
        if (value.StartsWith('#') ||
            value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!Uri.TryCreate(baseUri, value, out var resolved) || !resolved.IsAbsoluteUri ||
            (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps))
            return null;

        return new UriBuilder(resolved) { Fragment = string.Empty }.Uri.AbsoluteUri;
    }

    private static bool IsSameOrigin(Uri pageUri, Uri targetUri) =>
        string.Equals(pageUri.Scheme, targetUri.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(pageUri.IdnHost, targetUri.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        pageUri.Port == targetUri.Port;

    private static string Normalize(string? value) =>
        string.Join(' ', (value ?? string.Empty).Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static int CountWords(string text) =>
        text.Length == 0 ? 0 : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}
