using System.Globalization;
using AISEO.Application.SeoScoring.Models;

namespace AISEO.Application.SeoScoring.Rules;

public static class SeoDefaultRules
{
    public static IReadOnlyList<ISeoRule> Create()
    {
        return new ISeoRule[]
        {
            new HttpStatusRule(),
            new HttpsRule(),

            new TitleRule(),
            new MetaDescriptionRule(),
            new CanonicalRule(),
            new LanguageRule(),

            new SingleH1Rule(),
            new HeadingHierarchyRule(),
            new NonEmptyHeadingRule(),

            new ImageAltAttributeRule(),
            new EmptyAltDiagnosticRule(),

            new ContentQualityDiagnosticRule(),
            new MainContentTextDiagnosticRule(),
            new RepeatedMainContentParagraphDiagnosticRule(),
            new MainContentReadabilityDiagnosticRule(),
            new LinkQualityDiagnosticRule(),
            new StructuredDataDiagnosticRule(),
            new NoIndexDiagnosticRule()
        };
    }
}

internal sealed class HttpStatusRule : ISeoRule
{
    public string Code => "HTTP_STATUS";
    public SeoCategory Category => SeoCategory.Technical;
    public decimal Weight => 60m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (!input.StatusCode.HasValue)
            return SeoRuleEvaluation.NotApplicable();

        var status = input.StatusCode.Value;

        if (status >= 200 && status < 300)
            return SeoRuleEvaluation.Pass();

        var severity = status >= 500
            ? SeoIssueSeverity.Critical
            : status >= 400
                ? SeoIssueSeverity.High
                : SeoIssueSeverity.Medium;

        return SeoRuleEvaluation.Finding(
            0m,
            new SeoIssue(
                Code,
                Category,
                severity,
                $"Page returned HTTP {status}.",
                "Investigate the response and ensure the intended page returns a successful HTTP response.",
                $"HTTP {status}"));
    }
}

internal sealed class HttpsRule : ISeoRule
{
    public string Code => "HTTPS_NOT_ENABLED";
    public SeoCategory Category => SeoCategory.Technical;
    public decimal Weight => 40m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.RequestedUrl is null)
            return SeoRuleEvaluation.NotApplicable();

        if (!Uri.TryCreate(input.RequestedUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return SeoRuleEvaluation.Finding(
                0m,
                new SeoIssue(
                    "PAGE_URL_INVALID",
                    Category,
                    SeoIssueSeverity.High,
                    "Page URL is not a valid absolute HTTP or HTTPS URL.",
                    "Provide a valid absolute HTTP or HTTPS URL.",
                    input.RequestedUrl));
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
            return SeoRuleEvaluation.Pass();

        return SeoRuleEvaluation.Finding(
            0m,
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.High,
                "Page is not served over HTTPS.",
                "Configure HTTPS and redirect HTTP requests to the secure URL.",
                input.RequestedUrl));
    }
}

internal sealed class TitleRule : ISeoRule
{
    public string Code => "TITLE_MISSING";
    public SeoCategory Category => SeoCategory.Metadata;
    public decimal Weight => 35m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Title is null)
            return SeoRuleEvaluation.NotApplicable();

        var title = input.Title.Trim();

        if (title.Length == 0)
        {
            return SeoRuleEvaluation.Finding(
                0m,
                new SeoIssue(
                    Code,
                    Category,
                    SeoIssueSeverity.High,
                    "Page title is missing.",
                    "Add a unique and descriptive title for this page."));
        }

        if (title.Length >= 30 && title.Length <= 60)
            return SeoRuleEvaluation.Pass();

        var score = title.Length < 15 || title.Length > 70
            ? 60m
            : 75m;

        return SeoRuleEvaluation.Finding(
            score,
            new SeoIssue(
                "TITLE_LENGTH_OUT_OF_RANGE",
                Category,
                SeoIssueSeverity.Low,
                $"Title length is {title.Length} characters.",
                "Review the title length and make it concise and descriptive. The character range is a heuristic, not a strict Google requirement.",
                $"Length: {title.Length}"));
    }
}

internal sealed class MetaDescriptionRule : ISeoRule
{
    public string Code => "META_DESCRIPTION_MISSING";
    public SeoCategory Category => SeoCategory.Metadata;
    public decimal Weight => 35m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.MetaDescription is null)
            return SeoRuleEvaluation.NotApplicable();

        var description = input.MetaDescription.Trim();

        if (description.Length == 0)
        {
            return SeoRuleEvaluation.Finding(
                0m,
                new SeoIssue(
                    Code,
                    Category,
                    SeoIssueSeverity.Medium,
                    "Meta description is missing.",
                    "Write a unique description that accurately summarizes the page."));
        }

        if (description.Length >= 70 && description.Length <= 160)
            return SeoRuleEvaluation.Pass();

        var score = description.Length < 40 || description.Length > 200
            ? 60m
            : 75m;

        return SeoRuleEvaluation.Finding(
            score,
            new SeoIssue(
                "META_DESCRIPTION_LENGTH_OUT_OF_RANGE",
                Category,
                SeoIssueSeverity.Low,
                $"Meta description length is {description.Length} characters.",
                "Review the description length and make its content clear and relevant. The character range is a heuristic.",
                $"Length: {description.Length}"));
    }
}

internal sealed class CanonicalRule : ISeoRule
{
    public string Code => "CANONICAL_INVALID";
    public SeoCategory Category => SeoCategory.Metadata;
    public decimal Weight => 15m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.CanonicalUrl is null)
            return SeoRuleEvaluation.NotApplicable();

        if (string.IsNullOrWhiteSpace(input.CanonicalUrl))
        {
            return SeoRuleEvaluation.NotApplicable(
                new SeoIssue(
                    "CANONICAL_NOT_DECLARED",
                    Category,
                    SeoIssueSeverity.Info,
                    "No canonical URL was declared.",
                    "Consider a canonical URL when the page has duplicate or similar URL variants."));
        }

        if (Uri.TryCreate(input.CanonicalUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return SeoRuleEvaluation.Pass();
        }

        return SeoRuleEvaluation.Finding(
            0m,
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.High,
                "Canonical URL is not a valid absolute HTTP or HTTPS URL.",
                "Correct the canonical URL and verify that it points to the intended canonical page.",
                input.CanonicalUrl));
    }
}

internal sealed class LanguageRule : ISeoRule
{
    public string Code => "HTML_LANGUAGE_MISSING";
    public SeoCategory Category => SeoCategory.Metadata;
    public decimal Weight => 15m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Language is null)
            return SeoRuleEvaluation.NotApplicable();

        if (!string.IsNullOrWhiteSpace(input.Language))
            return SeoRuleEvaluation.Pass();

        return SeoRuleEvaluation.Finding(
            80m,
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Low,
                "HTML language attribute is missing.",
                "Set the appropriate language on the HTML element, for example lang=\"en\" or lang=\"fa-IR\"."));
    }
}

internal sealed class SingleH1Rule : ISeoRule
{
    public string Code => "H1_COUNT_INVALID";
    public SeoCategory Category => SeoCategory.Headings;
    public decimal Weight => 60m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        int? count = input.Headings is not null
            ? input.Headings.Count(x =>
                string.Equals(x.Level, "H1", StringComparison.OrdinalIgnoreCase))
            : input.H1Count;

        if (!count.HasValue)
            return SeoRuleEvaluation.NotApplicable();

        if (count.Value == 1)
            return SeoRuleEvaluation.Pass();

        if (count.Value == 0)
        {
            return SeoRuleEvaluation.Finding(
                0m,
                new SeoIssue(
                    Code,
                    Category,
                    SeoIssueSeverity.High,
                    "No H1 heading was found.",
                    "Add a clear primary heading that describes the main topic of the page."));
        }

        return SeoRuleEvaluation.Finding(
            60m,
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Medium,
                $"The page contains {count.Value} H1 headings.",
                "Review the heading structure and ensure the primary page topic is clearly represented.",
                $"H1 count: {count.Value}"));
    }
}

internal sealed class HeadingHierarchyRule : ISeoRule
{
    public string Code => "HEADING_HIERARCHY_SKIP";
    public SeoCategory Category => SeoCategory.Headings;
    public decimal Weight => 25m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Headings is null || input.Headings.Count == 0)
            return SeoRuleEvaluation.NotApplicable();

        var levels = input.Headings
            .Select(x => ParseLevel(x.Level))
            .Where(x => x.HasValue)
            .Select(x => x!.Value)
            .ToArray();

        if (levels.Length < 2)
            return SeoRuleEvaluation.Pass();

        for (var i = 1; i < levels.Length; i++)
        {
            if (levels[i] > levels[i - 1] + 1)
            {
                return SeoRuleEvaluation.Finding(
                    75m,
                    new SeoIssue(
                        Code,
                        Category,
                        SeoIssueSeverity.Low,
                        "Heading hierarchy skips one or more heading levels.",
                        "Organize headings in a logical hierarchy without unnecessary level skips.",
                        $"Previous: H{levels[i - 1]}, current: H{levels[i]}"));
            }
        }

        return SeoRuleEvaluation.Pass();
    }

    private static int? ParseLevel(string? level)
    {
        if (string.IsNullOrWhiteSpace(level) ||
            level.Length != 2 ||
            char.ToUpperInvariant(level[0]) != 'H' ||
            !char.IsDigit(level[1]))
            return null;

        var number = level[1] - '0';
        return number >= 1 && number <= 6 ? number : null;
    }
}

internal sealed class NonEmptyHeadingRule : ISeoRule
{
    public string Code => "EMPTY_HEADING_TEXT";
    public SeoCategory Category => SeoCategory.Headings;
    public decimal Weight => 15m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Headings is null || input.Headings.Count == 0)
            return SeoRuleEvaluation.NotApplicable();

        var emptyCount = input.Headings.Count(
            x => string.IsNullOrWhiteSpace(x.Text));

        if (emptyCount == 0)
            return SeoRuleEvaluation.Pass();

        var score = 100m *
            (input.Headings.Count - emptyCount) /
            input.Headings.Count;

        return SeoRuleEvaluation.Finding(
            Math.Round(score, 1),
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Medium,
                $"{emptyCount} heading elements have no text.",
                "Provide meaningful text for headings or remove unnecessary empty heading elements.",
                AffectedCount: emptyCount));
    }
}

internal sealed class ImageAltAttributeRule : ISeoRule
{
    public string Code => "IMAGE_ALT_ATTRIBUTE_MISSING";
    public SeoCategory Category => SeoCategory.Images;
    public decimal Weight => 100m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Images is null || input.Images.Count == 0)
            return SeoRuleEvaluation.NotApplicable();

        var missing = input.Images.Count(x => !x.HasAltAttribute);

        if (missing == 0)
            return SeoRuleEvaluation.Pass();

        var score = 100m *
            (input.Images.Count - missing) /
            input.Images.Count;

        return SeoRuleEvaluation.Finding(
            Math.Round(score, 1),
            new SeoIssue(
                Code,
                Category,
                missing == input.Images.Count
                    ? SeoIssueSeverity.High
                    : SeoIssueSeverity.Medium,
                $"{missing} images do not have an alt attribute.",
                "Add appropriate alternative text to informative images. Use alt=\"\" for genuinely decorative images.",
                $"Missing attribute: {missing}/{input.Images.Count}",
                missing));
    }
}

internal sealed class EmptyAltDiagnosticRule : ISeoRule
{
    public string Code => "EMPTY_ALT_REQUIRES_CONTEXT";
    public SeoCategory Category => SeoCategory.Images;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Images is null)
            return SeoRuleEvaluation.NotApplicable();

        var emptyAlt = input.Images.Count(x =>
            x.HasAltAttribute && string.IsNullOrWhiteSpace(x.Alt));

        if (emptyAlt == 0)
            return SeoRuleEvaluation.NotApplicable();

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                $"{emptyAlt} images have an explicitly empty alt attribute.",
                "Check whether these images are decorative. Empty alt is appropriate for decorative images, but informative images need descriptive alternative text.",
                AffectedCount: emptyAlt));
    }
}

internal sealed class ContentQualityDiagnosticRule : ISeoRule
{
    public string Code => "CONTENT_QUALITY_NOT_ASSESSED";
    public SeoCategory Category => SeoCategory.ContentQuality;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (!input.WordCount.HasValue &&
            !input.MainContentWordCount.HasValue &&
            !input.MainContentParagraphCount.HasValue &&
            !input.RepeatedMainContentParagraphCount.HasValue &&
            !input.MainContentSentenceCount.HasValue &&
            !input.MainContentLongSentenceCount.HasValue &&
            !input.MainContentAverageWordsPerSentence.HasValue)
        {
            return SeoRuleEvaluation.NotApplicable();
        }

        var evidence =
            $"Visible words: {input.WordCount?.ToString() ?? "unavailable"}; " +
            $"main-content words: {input.MainContentWordCount?.ToString() ?? "unavailable"}; " +
            $"paragraphs: {input.MainContentParagraphCount?.ToString() ?? "unavailable"}; " +
            $"repeated paragraphs: {input.RepeatedMainContentParagraphCount?.ToString() ?? "unavailable"}; " +
            $"sentences: {input.MainContentSentenceCount?.ToString() ?? "unavailable"}; " +
            $"long sentences (>25 words): {input.MainContentLongSentenceCount?.ToString() ?? "unavailable"}; " +
            $"average words per sentence: {input.MainContentAverageWordsPerSentence?.ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable"}";

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                "Content quality is only partially assessed. Structural text and sentence-readability signals are collected, but semantic relevance, factual accuracy, cross-page originality and language-aware readability are not scored.",
                "Use these metrics as diagnostics only. Add validated language-aware readability, topical relevance and cross-page similarity analysis before assigning a content-quality score.",
                evidence));
    }
}

internal sealed class MainContentTextDiagnosticRule : ISeoRule
{
    public string Code => "MAIN_CONTENT_TEXT_NOT_DETECTED";
    public SeoCategory Category => SeoCategory.ContentQuality;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (!input.MainContentWordCount.HasValue || input.MainContentWordCount.Value > 0)
            return SeoRuleEvaluation.NotApplicable();

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                "No readable text was extracted from the selected main content area.",
                "Check whether the page content is rendered by JavaScript or uses a non-standard content container. This extraction signal does not prove that the page appears empty to visitors.",
                "Main-content words: 0"));
    }
}

internal sealed class RepeatedMainContentParagraphDiagnosticRule : ISeoRule
{
    public string Code => "CONTENT_DUPLICATE_PARAGRAPHS";
    public SeoCategory Category => SeoCategory.ContentQuality;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (!input.RepeatedMainContentParagraphCount.HasValue ||
            input.RepeatedMainContentParagraphCount.Value <= 0)
        {
            return SeoRuleEvaluation.NotApplicable();
        }

        var repeatedCount = input.RepeatedMainContentParagraphCount.Value;
        var paragraphCount = input.MainContentParagraphCount?.ToString() ?? "unavailable";

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                $"{repeatedCount} main-content paragraph occurrence(s) repeat another paragraph on this page.",
                "Review repeated paragraphs in context. Repetition may be intentional and is not, by itself, proof of a search-engine duplicate-content issue.",
                $"Paragraphs: {paragraphCount}; repeated occurrences: {repeatedCount}",
                repeatedCount));
    }
}

internal sealed class MainContentReadabilityDiagnosticRule : ISeoRule
{
    private const int LongSentenceWordThreshold = 25;

    public string Code => "CONTENT_LONG_SENTENCES";
    public SeoCategory Category => SeoCategory.ContentQuality;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (!input.MainContentLongSentenceCount.HasValue ||
            input.MainContentLongSentenceCount.Value <= 0)
        {
            return SeoRuleEvaluation.NotApplicable();
        }

        var longSentenceCount = input.MainContentLongSentenceCount.Value;
        var sentenceCount = input.MainContentSentenceCount?.ToString() ?? "unavailable";
        var averageWords = input.MainContentAverageWordsPerSentence?
            .ToString("0.0", CultureInfo.InvariantCulture) ?? "unavailable";

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                $"{longSentenceCount} main-content sentence(s) contain more than {LongSentenceWordThreshold} words.",
                "Consider splitting long sentences into shorter, clearer sentences. This is a heuristic diagnostic and may not apply equally to every language or writing style.",
                $"Sentences: {sentenceCount}; long sentences (>25 words): {longSentenceCount}; average words per sentence: {averageWords}",
                longSentenceCount));
    }
}

internal sealed class LinkQualityDiagnosticRule : ISeoRule
{
    public string Code => "LINK_QUALITY_NOT_ASSESSED";
    public SeoCategory Category => SeoCategory.Links;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Links is null)
            return SeoRuleEvaluation.NotApplicable();

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                "Link quality is not scored in version 1.",
                "Add site-wide internal link graph analysis, accessible anchor-name detection and orphan-page detection.",
                $"Extracted unique links: {input.Links.Count}"));
    }
}

internal sealed class StructuredDataDiagnosticRule : ISeoRule
{
    public string Code => "STRUCTURED_DATA_NOT_FOUND";
    public SeoCategory Category => SeoCategory.Metadata;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.StructuredData is null || input.StructuredData.Count > 0)
            return SeoRuleEvaluation.NotApplicable();

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                "No JSON-LD structured data was detected.",
                "Consider adding structured data only when it accurately describes the page. Its absence is not automatically an SEO error."));
    }
}

internal sealed class NoIndexDiagnosticRule : ISeoRule
{
    public string Code => "NOINDEX_DIRECTIVE_DETECTED";
    public SeoCategory Category => SeoCategory.Technical;
    public decimal Weight => 0m;

    public SeoRuleEvaluation Evaluate(SeoScoreInput input)
    {
        if (input.Robots is null)
            return SeoRuleEvaluation.NotApplicable();

        var directives = input.Robots.Split(
            new[] { ',', ' ', ';' },
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);

        var hasNoIndex = directives.Any(x =>
            string.Equals(x, "noindex", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(x, "none", StringComparison.OrdinalIgnoreCase));

        if (!hasNoIndex)
            return SeoRuleEvaluation.NotApplicable();

        return SeoRuleEvaluation.NotApplicable(
            new SeoIssue(
                Code,
                Category,
                SeoIssueSeverity.Info,
                "A noindex directive was detected.",
                "Confirm that preventing search engine indexing is intentional. Do not remove the directive automatically."));
    }
}
