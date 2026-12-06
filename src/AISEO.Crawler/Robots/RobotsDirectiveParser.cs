namespace AISEO.Crawler.Robots;

public sealed record RobotsDirectiveSet(
    IReadOnlyList<string> Directives,
    bool NoIndex,
    bool NoFollow,
    string EffectiveValue);

/// <summary>
/// Combines generic/meta and matching X-Robots-Tag directives. Restrictive
/// directives win: a later "index" or "follow" does not undo noindex/nofollow.
/// </summary>
public static class RobotsDirectiveParser
{
    public static RobotsDirectiveSet Parse(
        IEnumerable<string> metaValues,
        IEnumerable<string> xRobotsTagValues,
        string userAgent = "AISEO-Crawler")
    {
        ArgumentNullException.ThrowIfNull(metaValues);
        ArgumentNullException.ThrowIfNull(xRobotsTagValues);

        var directives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in metaValues)
            AddDirectives(value, directives);

        foreach (var header in xRobotsTagValues)
        {
            string? activeAgent = null;
            foreach (var token in (header ?? string.Empty).Split(','))
            {
                var item = token.Trim();
                if (item.Length == 0)
                    continue;

                var colon = item.IndexOf(':');
                if (colon > 0)
                {
                    activeAgent = item[..colon].Trim();
                    item = item[(colon + 1)..].Trim();
                }

                if (activeAgent is not null &&
                    !userAgent.Contains(activeAgent, StringComparison.OrdinalIgnoreCase))
                    continue;

                AddDirectives(item, directives);
            }
        }

        var noIndex = directives.Contains("noindex") || directives.Contains("none");
        var noFollow = directives.Contains("nofollow") || directives.Contains("none");
        var effective = directives.Count == 0
            ? string.Empty
            : string.Join(',', new[]
            {
                noIndex ? "noindex" : directives.Contains("index") ? "index" : null,
                noFollow ? "nofollow" : directives.Contains("follow") ? "follow" : null
            }.Where(value => value is not null));

        return new RobotsDirectiveSet(
            directives.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray(),
            noIndex,
            noFollow,
            effective);
    }

    private static void AddDirectives(string value, ISet<string> directives)
    {
        foreach (var token in value.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directive = token.Trim().TrimEnd('.');
            if (directive.Length > 0)
                directives.Add(directive.ToLowerInvariant());
        }
    }
}
