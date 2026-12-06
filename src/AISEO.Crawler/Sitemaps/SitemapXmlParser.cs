using System.Xml;
using System.Xml.Linq;

namespace AISEO.Crawler.Sitemaps;

public enum SitemapDocumentKind
{
    UrlSet,
    Index
}

public sealed record SitemapDocument(
    SitemapDocumentKind Kind,
    IReadOnlyList<Uri> Locations,
    bool WasTruncated);

/// <summary>
/// Parses sitemap urlset and sitemapindex documents without resolving external
/// entities or permitting DTD declarations.
/// </summary>
public sealed class SitemapXmlParser
{
    public const int MaximumEntriesPerDocument = 50_000;
    public const long MaximumCharactersPerDocument = 2_000_000;

    public SitemapDocument Parse(string xml, int maximumEntries = MaximumEntriesPerDocument)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (maximumEntries is < 1 or > MaximumEntriesPerDocument)
            throw new ArgumentOutOfRangeException(nameof(maximumEntries));

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumCharactersPerDocument,
            IgnoreComments = true,
            IgnoreWhitespace = true
        };

        using var stringReader = new StringReader(xml);
        using var xmlReader = XmlReader.Create(stringReader, settings);
        var document = XDocument.Load(xmlReader, LoadOptions.None);
        var root = document.Root ?? throw new XmlException("The sitemap document has no root element.");

        var kind = root.Name.LocalName.ToLowerInvariant() switch
        {
            "urlset" => SitemapDocumentKind.UrlSet,
            "sitemapindex" => SitemapDocumentKind.Index,
            _ => throw new XmlException("The XML root is not a sitemap urlset or sitemapindex.")
        };

        var expectedElement = kind == SitemapDocumentKind.UrlSet ? "url" : "sitemap";
        var locations = new List<Uri>();
        var truncated = false;

        foreach (var entry in root.Elements().Where(element =>
                     element.Name.LocalName.Equals(expectedElement, StringComparison.OrdinalIgnoreCase)))
        {
            var rawLocation = entry.Elements()
                .FirstOrDefault(element => element.Name.LocalName.Equals("loc", StringComparison.OrdinalIgnoreCase))
                ?.Value.Trim();

            if (string.IsNullOrWhiteSpace(rawLocation) ||
                !Uri.TryCreate(rawLocation, UriKind.Absolute, out var location) ||
                (location.Scheme != Uri.UriSchemeHttp && location.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(location.UserInfo))
                continue;

            if (locations.Count >= maximumEntries)
            {
                truncated = true;
                break;
            }

            locations.Add(new UriBuilder(location) { Fragment = string.Empty }.Uri);
        }

        return new SitemapDocument(
            kind,
            locations.DistinctBy(uri => uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase).ToArray(),
            truncated);
    }
}
