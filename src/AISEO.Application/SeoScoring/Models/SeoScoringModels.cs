namespace AISEO.Application.SeoScoring.Models;

public enum SeoCategory
{
    Technical,
    Metadata,
    ContentQuality,
    Headings,
    Images,
    Links
}

public enum SeoIssueSeverity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4
}

// Property names intentionally match HtmlPageAnalysis JSON.
public sealed record SeoScoreInput
{
    public string? RequestedUrl { get; init; }
    public int? StatusCode { get; init; }

    public string? Title { get; init; }
    public string? MetaDescription { get; init; }
    public string? CanonicalUrl { get; init; }
    public string? Robots { get; init; }
    public string? Language { get; init; }

    public int? WordCount { get; init; }
    public int? MainContentWordCount { get; init; }
    public int? MainContentParagraphCount { get; init; }
    public int? RepeatedMainContentParagraphCount { get; init; }
    public int? MainContentSentenceCount { get; init; }
    public int? MainContentLongSentenceCount { get; init; }
    public decimal? MainContentAverageWordsPerSentence { get; init; }
    public int? H1Count { get; init; }
    public int? H2Count { get; init; }

    public int? InternalLinkCount { get; init; }
    public int? ExternalLinkCount { get; init; }

    // Retained for JSON compatibility.
    // Not used for scoring because it combines empty and missing alt.
    public int? ImagesMissingAltCount { get; init; }

    public string? OpenGraphTitle { get; init; }
    public string? OpenGraphDescription { get; init; }
    public string? OpenGraphImage { get; init; }

    public string? TwitterTitle { get; init; }
    public string? TwitterDescription { get; init; }
    public string? TwitterImage { get; init; }

    public IReadOnlyList<SeoHeadingInput>? Headings { get; init; }
    public IReadOnlyList<SeoLinkInput>? Links { get; init; }
    public IReadOnlyList<SeoImageInput>? Images { get; init; }
    public IReadOnlyList<SeoStructuredDataInput>? StructuredData { get; init; }
}

public sealed record SeoHeadingInput(string Level, string Text);

public sealed record SeoLinkInput(
    string Url,
    string Text,
    string Rel,
    bool IsInternal,
    bool IsNoFollow);

public sealed record SeoImageInput(
    string Url,
    string Alt,
    bool HasAltAttribute);

public sealed record SeoStructuredDataInput(
    string Json,
    IReadOnlyList<string> Types);

public sealed record SeoIssue(
    string Code,
    SeoCategory Category,
    SeoIssueSeverity Severity,
    string Message,
    string Recommendation,
    string? Evidence = null,
    int? AffectedCount = null);

public sealed record SeoCategoryScore(
    SeoCategory Category,
    int Weight,
    decimal? Score,
    decimal AssessedWeight,
    int ApplicableRules,
    int TotalScoringRules,
    int CoveragePercent);

public sealed record SeoScoreResult(
    decimal? OverallScore,
    int CoveragePercent,
    IReadOnlyList<SeoCategoryScore> Categories,
    IReadOnlyList<SeoIssue> Issues,
    string ScoringVersion);
