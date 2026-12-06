using AISEO.Application.SeoScoring.Models;
using AISEO.Crawler.Parsing;

namespace AISEO.Worker;

/// <summary>
/// Maps the deterministic crawler output into the versioned SEO scoring contract.
/// This keeps the Application layer independent from the Crawler implementation.
/// </summary>
public static class CrawlSeoScoreMapper
{
    public static SeoScoreInput FromAnalysis(HtmlPageAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);

        return new SeoScoreInput
        {
            RequestedUrl = analysis.RequestedUrl,
            StatusCode = analysis.StatusCode.HasValue
                ? (int)analysis.StatusCode.Value
                : null,
            Title = analysis.Title,
            MetaDescription = analysis.MetaDescription,
            CanonicalUrl = analysis.CanonicalUrl,
            Robots = string.IsNullOrWhiteSpace(analysis.EffectiveRobots) ? analysis.Robots : analysis.EffectiveRobots,
            Language = analysis.Language,
            WordCount = analysis.WordCount,
            MainContentWordCount = analysis.MainContentWordCount,
            MainContentParagraphCount = analysis.MainContentParagraphCount,
            RepeatedMainContentParagraphCount = analysis.RepeatedMainContentParagraphCount,
            MainContentSentenceCount = analysis.MainContentSentenceCount,
            MainContentLongSentenceCount = analysis.MainContentLongSentenceCount,
            MainContentAverageWordsPerSentence = analysis.MainContentAverageWordsPerSentence,
            H1Count = analysis.H1Count,
            H2Count = analysis.H2Count,
            InternalLinkCount = analysis.InternalLinkCount,
            ExternalLinkCount = analysis.ExternalLinkCount,
            ImagesMissingAltCount = analysis.ImagesMissingAltCount,
            OpenGraphTitle = analysis.OpenGraphTitle,
            OpenGraphDescription = analysis.OpenGraphDescription,
            OpenGraphImage = analysis.OpenGraphImage,
            TwitterTitle = analysis.TwitterTitle,
            TwitterDescription = analysis.TwitterDescription,
            TwitterImage = analysis.TwitterImage,
            Headings = analysis.Headings
                .Select(item => new SeoHeadingInput(item.Level, item.Text))
                .ToArray(),
            Links = analysis.Links
                .Select(item => new SeoLinkInput(
                    item.Url,
                    item.Text,
                    item.Rel,
                    item.IsInternal,
                    item.IsNoFollow))
                .ToArray(),
            Images = analysis.Images
                .Select(item => new SeoImageInput(
                    item.Url,
                    item.Alt,
                    item.HasAltAttribute))
                .ToArray(),
            StructuredData = analysis.StructuredData
                .Select(item => new SeoStructuredDataInput(item.Json, item.Types))
                .ToArray()
        };
    }
}
