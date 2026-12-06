using AISEO.Crawler.Parsing;
using AISEO.Crawler.Robots;

namespace AISEO.Crawler.Frontier;

/// <summary>
/// Centralizes crawl admission decisions shared by the durable worker and
/// policy tests. Page-level nofollow suppresses all outgoing link discovery.
/// </summary>
public static class CrawlAdmissionPolicy
{
    public static RobotsDecision EvaluatePage(Uri pageUri, RobotsPolicy robotsPolicy, string userAgent) =>
        robotsPolicy.Evaluate(pageUri, userAgent);

    public static IReadOnlyList<Uri> GetFollowableLinks(
        HtmlPageAnalysis analysis,
        Uri siteOrigin,
        RobotsPolicy robotsPolicy,
        string userAgent)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(siteOrigin);
        ArgumentNullException.ThrowIfNull(robotsPolicy);

        if (analysis.IsNoFollow)
            return Array.Empty<Uri>();

        var baseUri = new Uri(analysis.RequestedUrl);
        return analysis.Links
            .Where(link => link.IsInternal && !link.IsNoFollow)
            .Select(link => Uri.TryCreate(baseUri, link.Url, out var target) ? target : null)
            .Where(target => target is not null &&
                             IsSameOrigin(siteOrigin, target) &&
                             robotsPolicy.IsAllowed(target, userAgent))
            .Cast<Uri>()
            .DistinctBy(Normalize, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool IsSameOrigin(Uri left, Uri right) =>
        string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(left.IdnHost, right.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        left.Port == right.Port;

    private static string Normalize(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        if ((builder.Scheme == Uri.UriSchemeHttp && builder.Port == 80) ||
            (builder.Scheme == Uri.UriSchemeHttps && builder.Port == 443))
            builder.Port = -1;
        return builder.Uri.AbsoluteUri;
    }
}
