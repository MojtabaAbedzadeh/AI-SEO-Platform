using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace AISEO.Crawler.Parsing;

public sealed record SeoHeading(string Level, string Text);

public sealed record SeoLink(string Url, string Text, string Rel, bool IsInternal, bool IsNoFollow);

public sealed record SeoImage(string Url, string Alt, bool HasAltAttribute);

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
    int H2Count);

/// <summary>
/// Extracts deterministic on-page SEO signals from an HTML document.
/// This parser does not fetch URLs or follow links.
/// </summary>
public sealed class HtmlPageParser
{
    private readonly HtmlParser _parser = new();

    public HtmlPageAnalysis Parse(
        string html,
        Uri pageUri,
        HttpStatusCode? statusCode = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(pageUri);

        if (!pageUri.IsAbsoluteUri ||
            (pageUri.Scheme != Uri.UriSchemeHttp && pageUri.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException("The page URI must be an absolute HTTP or HTTPS URL.", nameof(pageUri));

        var document = _parser.ParseDocument(html);
        var title = Normalize(document.QuerySelector("title")?.TextContent);
        var description = Normalize(document.QuerySelector("meta[name='description' i]")?.GetAttribute("content"));
        var robots = Normalize(document.QuerySelector("meta[name='robots' i]")?.GetAttribute("content"));
        var language = Normalize(document.DocumentElement?.GetAttribute("lang"));

        var canonicalHref = document.QuerySelector("link[rel~='canonical' i]")?.GetAttribute("href");
        var canonicalUrl = ResolveUrl(pageUri, canonicalHref) ?? string.Empty;

        var headings = document.QuerySelectorAll("h1,h2,h3,h4,h5,h6")
            .Select(element => new SeoHeading(
                element.LocalName.ToUpperInvariant(),
                Normalize(element.TextContent)))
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
        var internalCount = links.Count(link => link.IsInternal);
        var externalCount = links.Length - internalCount;

        return new HtmlPageAnalysis(
            pageUri.AbsoluteUri,
            title,
            description,
            canonicalUrl,
            robots,
            language,
            statusCode,
            headings,
            links,
            images,
            wordCount,
            internalCount,
            externalCount,
            images.Count(image => !image.HasAltAttribute || string.IsNullOrWhiteSpace(image.Alt)),
            headings.Count(heading => heading.Level == "H1"),
            headings.Count(heading => heading.Level == "H2"));
    }

    private static SeoLink? CreateLink(Uri pageUri, IElement element)
    {
        var resolved = ResolveUrl(pageUri, element.GetAttribute("href"));
        if (resolved is null)
            return null;

        var rel = Normalize(element.GetAttribute("rel"));
        return new SeoLink(
            resolved,
            Normalize(element.TextContent),
            rel,
            IsSameOrigin(pageUri, new Uri(resolved)),
            rel.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("nofollow", StringComparer.OrdinalIgnoreCase));
    }

    private static SeoImage? CreateImage(Uri pageUri, IElement element)
    {
        var source = element.GetAttribute("src");
        if (string.IsNullOrWhiteSpace(source))
            source = element.GetAttribute("data-src");

        var resolved = ResolveUrl(pageUri, source);
        if (resolved is null)
            return null;

        var hasAlt = element.HasAttribute("alt");
        return new SeoImage(resolved, Normalize(element.GetAttribute("alt")), hasAlt);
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

        if (!Uri.TryCreate(baseUri, value, out var resolved) ||
            !resolved.IsAbsoluteUri ||
            (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps))
            return null;

        var builder = new UriBuilder(resolved) { Fragment = string.Empty };
        return builder.Uri.AbsoluteUri;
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
