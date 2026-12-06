using System.Net;
using System.Text.RegularExpressions;

namespace AISEO.Crawler.Robots;

public sealed record RobotsRule(string Pattern, bool Allow, int Specificity);

public sealed record RobotsDecision(bool IsAllowed, string Reason, string? MatchedRule);

public sealed class RobotsPolicy
{
    private readonly IReadOnlyList<RobotsGroup> _groups;
    private readonly bool _failClosed;

    internal RobotsPolicy(
        IReadOnlyList<RobotsGroup> groups,
        IReadOnlyList<Uri> sitemapUrls,
        string status,
        bool failClosed = false)
    {
        _groups = groups;
        SitemapUrls = sitemapUrls;
        Status = status;
        _failClosed = failClosed;
    }

    public IReadOnlyList<Uri> SitemapUrls { get; }
    public string Status { get; }

    public RobotsDecision Evaluate(Uri target, string userAgent)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.IsAbsoluteUri ||
            (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps))
            return new RobotsDecision(false, "invalid_target", null);

        if (_failClosed)
            return new RobotsDecision(false, "robots_malformed_fail_closed", "Disallow: /");

        var agent = string.IsNullOrWhiteSpace(userAgent) ? "AISEO-Crawler" : userAgent.Trim();
        var matchingGroups = _groups
            .SelectMany(group => group.UserAgents
                .Where(token => token == "*" || agent.Contains(token, StringComparison.OrdinalIgnoreCase))
                .Select(token => (Group: group, Token: token)))
            .ToArray();

        var specificMatches = matchingGroups
            .Where(match => match.Token != "*")
            .ToArray();

        var selectedGroups = specificMatches.Length > 0
            ? specificMatches
                .Where(match => match.Token.Length == specificMatches.Max(item => item.Token.Length))
                .Select(match => match.Group)
                .Distinct()
                .ToArray()
            : matchingGroups.Where(match => match.Token == "*")
                .Select(match => match.Group)
                .Distinct()
                .ToArray();

        var pathAndQuery = target.GetComponents(UriComponents.PathAndQuery, UriFormat.UriEscaped);
        if (string.IsNullOrEmpty(pathAndQuery))
            pathAndQuery = "/";
        else if (!pathAndQuery.StartsWith('/'))
            pathAndQuery = "/" + pathAndQuery;

        var matched = selectedGroups
            .SelectMany(group => group.Rules)
            .Where(rule => Matches(rule.Pattern, pathAndQuery))
            .OrderByDescending(rule => rule.Specificity)
            .ThenByDescending(rule => rule.Allow)
            .FirstOrDefault();

        return matched is null
            ? new RobotsDecision(true, "allowed_by_default", null)
            : new RobotsDecision(matched.Allow,
                matched.Allow ? "allowed_by_rule" : "disallowed_by_rule",
                $"{(matched.Allow ? "Allow" : "Disallow")}: {matched.Pattern}");
    }

    public bool IsAllowed(Uri target, string userAgent) => Evaluate(target, userAgent).IsAllowed;

    internal static RobotsPolicy AllowAll(string status) =>
        new(Array.Empty<RobotsGroup>(), Array.Empty<Uri>(), status);

    internal static RobotsPolicy DisallowAll(string status) =>
        new(Array.Empty<RobotsGroup>(), Array.Empty<Uri>(), status, failClosed: true);

    private static bool Matches(string pattern, string pathAndQuery)
    {
        if (pattern.Length == 0 || !pattern.StartsWith('/'))
            return false;

        var anchoredAtEnd = pattern.EndsWith('$');
        var expression = Regex.Escape(anchoredAtEnd ? pattern[..^1] : pattern)
            .Replace(@"\*", ".*", StringComparison.Ordinal);
        expression = "^" + expression + (anchoredAtEnd ? "$" : string.Empty);

        try
        {
            return Regex.IsMatch(pathAndQuery, expression,
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

internal sealed record RobotsGroup(IReadOnlyList<string> UserAgents, IReadOnlyList<RobotsRule> Rules);

/// <summary>
/// Parses the robots.txt user-agent groups and RFC-style Allow/Disallow rules.
/// Unknown extension directives are ignored. Invalid-only files fail closed.
/// </summary>
public sealed class RobotsTxtParser
{
    public const int MaximumLineLength = 4096;
    public const int MaximumLines = 10_000;

    public RobotsPolicy Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var groups = new List<MutableGroup>();
        var sitemapUrls = new List<Uri>();
        MutableGroup? current = null;
        var malformedLines = 0;
        var lineCount = 0;

        using var reader = new StringReader(content.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } rawLine)
        {
            if (++lineCount > MaximumLines)
            {
                malformedLines++;
                break;
            }

            if (rawLine.Length > MaximumLineLength)
            {
                malformedLines++;
                continue;
            }

            var comment = rawLine.IndexOf('#');
            var line = (comment >= 0 ? rawLine[..comment] : rawLine).Trim();
            if (line.Length == 0)
                continue;

            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                malformedLines++;
                continue;
            }

            var directive = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();

            if (directive.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Length == 0)
                {
                    malformedLines++;
                    continue;
                }

                if (current is null || current.Rules.Count > 0)
                {
                    current = new MutableGroup();
                    groups.Add(current);
                }

                current.UserAgents.Add(value.ToLowerInvariant());
                continue;
            }

            if (directive.Equals("sitemap", StringComparison.OrdinalIgnoreCase))
            {
                if (Uri.TryCreate(value, UriKind.Absolute, out var sitemapUri) &&
                    IsHttpUri(sitemapUri) &&
                    string.IsNullOrEmpty(sitemapUri.UserInfo))
                    sitemapUrls.Add(new UriBuilder(sitemapUri) { Fragment = string.Empty }.Uri);
                continue;
            }

            if (directive.Equals("allow", StringComparison.OrdinalIgnoreCase) ||
                directive.Equals("disallow", StringComparison.OrdinalIgnoreCase))
            {
                if (current is null)
                {
                    malformedLines++;
                    continue;
                }

                // An empty Disallow value means no restriction.
                if (value.Length == 0)
                    continue;

                if (!value.StartsWith('/'))
                {
                    malformedLines++;
                    continue;
                }

                var allow = directive.Equals("allow", StringComparison.OrdinalIgnoreCase);
                var specificity = value.Count(character => character != '*' && character != '$');
                current.Rules.Add(new RobotsRule(value, allow, specificity));
            }
        }

        var parsedGroups = groups
            .Where(group => group.UserAgents.Count > 0)
            .Select(group => new RobotsGroup(
                group.UserAgents.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                group.Rules.ToArray()))
            .ToArray();

        var status = malformedLines > 0 ? "malformed" : "available";
        var failClosed = parsedGroups.Length == 0 && malformedLines > 0;
        return new RobotsPolicy(
            parsedGroups,
            sitemapUrls.DistinctBy(uri => uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase).ToArray(),
            status,
            failClosed);
    }

    private static bool IsHttpUri(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    private sealed class MutableGroup
    {
        public List<string> UserAgents { get; } = [];
        public List<RobotsRule> Rules { get; } = [];
    }
}
