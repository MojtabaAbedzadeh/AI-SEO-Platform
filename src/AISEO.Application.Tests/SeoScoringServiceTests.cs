using System.Net;
using System.Text.Json;
using AISEO.Application.SeoScoring.Models;
using AISEO.Application.SeoScoring.Rules;
using AISEO.Application.SeoScoring.Services;
using AISEO.Crawler.Parsing;
using Xunit;

namespace AISEO.Application.Tests;

public sealed class SeoScoringServiceTests
{
    private readonly SeoScoringService _service =
        SeoScoringService.CreateDefault();

    [Fact]
    public void ScoresAvailableSignalsAndReportsCoverage()
    {
        var result = _service.Score(CreateCompleteInput());

        Assert.Equal(100m, result.OverallScore);
        Assert.Equal(70, result.CoveragePercent);
        Assert.Equal("1.2.0", result.ScoringVersion);

        Assert.Equal(
            100m,
            result.Categories.Single(
                item => item.Category == SeoCategory.Metadata).Score);

        Assert.Null(
            result.Categories.Single(
                item => item.Category == SeoCategory.ContentQuality).Score);
    }

    [Fact]
    public void MissingTitleAndDescriptionReduceMetadataScore()
    {
        var input = CreateCompleteInput() with
        {
            Title = "",
            MetaDescription = ""
        };

        var result = _service.Score(input);

        var metadata = result.Categories.Single(
            item => item.Category == SeoCategory.Metadata);

        Assert.True(metadata.Score < 100m);
        Assert.Contains(result.Issues, issue => issue.Code == "TITLE_MISSING");
        Assert.Contains(result.Issues, issue => issue.Code == "META_DESCRIPTION_MISSING");
    }

    [Fact]
    public void EmptyAltDoesNotReduceImageScore()
    {
        var input = CreateCompleteInput() with
        {
            Images = new[]
            {
                new SeoImageInput(
                    "https://example.com/decorative.png",
                    "",
                    true)
            }
        };

        var result = _service.Score(input);

        var images = result.Categories.Single(
            item => item.Category == SeoCategory.Images);

        Assert.Equal(100m, images.Score);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "EMPTY_ALT_REQUIRES_CONTEXT");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
    }

    [Fact]
    public void MissingAltAttributeReducesImageScore()
    {
        var input = CreateCompleteInput() with
        {
            Images = new[]
            {
                new SeoImageInput(
                    "https://example.com/one.png",
                    "",
                    false),

                new SeoImageInput(
                    "https://example.com/two.png",
                    "Description",
                    true)
            }
        };

        var result = _service.Score(input);

        var images = result.Categories.Single(
            item => item.Category == SeoCategory.Images);

        Assert.Equal(50m, images.Score);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "IMAGE_ALT_ATTRIBUTE_MISSING");
    }

    [Fact]
    public void EmptyImageCollectionIsNotPenalized()
    {
        var input = CreateCompleteInput() with
        {
            Images = Array.Empty<SeoImageInput>()
        };

        var result = _service.Score(input);

        var images = result.Categories.Single(
            item => item.Category == SeoCategory.Images);

        Assert.Null(images.Score);
        Assert.Equal(60, result.CoveragePercent);
    }

    [Fact]
    public void MissingCanonicalIsInformationalAndNotPenalized()
    {
        var input = CreateCompleteInput() with
        {
            CanonicalUrl = ""
        };

        var result = _service.Score(input);

        var metadata = result.Categories.Single(
            item => item.Category == SeoCategory.Metadata);

        Assert.Equal(100m, metadata.Score);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "CANONICAL_NOT_DECLARED");
    }

    [Fact]
    public void ServerErrorProducesCriticalIssue()
    {
        var input = CreateCompleteInput() with
        {
            StatusCode = 500
        };

        var result = _service.Score(input);

        var technical = result.Categories.Single(
            item => item.Category == SeoCategory.Technical);

        Assert.Equal(40m, technical.Score);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "HTTP_STATUS" &&
                     issue.Severity == SeoIssueSeverity.Critical);
    }

    [Fact]
    public void NoAvailableDataReturnsNullScore()
    {
        var result = _service.Score(new SeoScoreInput());

        Assert.Null(result.OverallScore);
        Assert.Equal(0, result.CoveragePercent);
    }

    [Fact]
    public void DuplicateMainContentParagraphsAreInformationalAndDoNotChangeScore()
    {
        var input = CreateCompleteInput() with
        {
            MainContentWordCount = 420,
            MainContentParagraphCount = 5,
            RepeatedMainContentParagraphCount = 1
        };

        var result = _service.Score(input);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "CONTENT_DUPLICATE_PARAGRAPHS");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
        Assert.Equal(1, issue.AffectedCount);
        Assert.Equal(100m, result.OverallScore);
        Assert.Equal(70, result.CoveragePercent);
    }

    [Fact]
    public void MissingMainContentTextIsInformationalAndDoesNotChangeScore()
    {
        var input = CreateCompleteInput() with
        {
            MainContentWordCount = 0,
            MainContentParagraphCount = 0,
            RepeatedMainContentParagraphCount = 0
        };

        var result = _service.Score(input);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "MAIN_CONTENT_TEXT_NOT_DETECTED");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
        Assert.Equal(100m, result.OverallScore);
        Assert.Equal(70, result.CoveragePercent);
    }

    [Fact]
    public void LongMainContentSentencesAreInformationalAndDoNotChangeScore()
    {
        var input = CreateCompleteInput() with
        {
            MainContentSentenceCount = 2,
            MainContentLongSentenceCount = 1,
            MainContentAverageWordsPerSentence = 15.5m
        };

        var result = _service.Score(input);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "CONTENT_LONG_SENTENCES");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
        Assert.Equal(1, issue.AffectedCount);
        Assert.Equal(100m, result.OverallScore);
        Assert.Equal(70, result.CoveragePercent);
    }

    [Fact]
    public void LegacyAnalysisWithoutMainContentMetricsDoesNotProduceFalseWarnings()
    {
        const string legacyJson = """
            {
              "RequestedUrl": "https://example.com/page",
              "WordCount": 250
            }
            """;

        var input = JsonSerializer.Deserialize<SeoScoreInput>(legacyJson);

        Assert.NotNull(input);
        Assert.Null(input.MainContentWordCount);
        Assert.Null(input.MainContentParagraphCount);
        Assert.Null(input.RepeatedMainContentParagraphCount);
        Assert.Null(input.MainContentSentenceCount);
        Assert.Null(input.MainContentLongSentenceCount);
        Assert.Null(input.MainContentAverageWordsPerSentence);

        var result = _service.Score(input);

        Assert.DoesNotContain(
            result.Issues,
            issue => issue.Code == "MAIN_CONTENT_TEXT_NOT_DETECTED" ||
                     issue.Code == "CONTENT_DUPLICATE_PARAGRAPHS" ||
                     issue.Code == "CONTENT_LONG_SENTENCES");
    }

    [Fact]
    public void DeserializesActualCrawlerAnalysisJsonShape()
    {
        var analysis = new HtmlPageAnalysis(
            "https://example.com/",
            "Example page title for testing",
            "A descriptive page description for testing purposes.",
            "https://example.com/",
            "index,follow",
            "en",
            HttpStatusCode.OK,
            new[]
            {
                new SeoHeading("H1", "Main heading")
            },
            Array.Empty<SeoLink>(),
            new[]
            {
                new SeoImage("https://example.com/image.png", "", true)
            },
            250,
            0,
            0,
            1,
            1,
            0,
            "",
            "",
            "",
            "",
            "",
            "",
            Array.Empty<SeoAlternateLanguage>(),
            Array.Empty<SeoStructuredData>())
        {
            MainContentWordCount = 250,
            MainContentParagraphCount = 3,
            RepeatedMainContentParagraphCount = 0,
            MainContentSentenceCount = 12,
            MainContentLongSentenceCount = 2,
            MainContentAverageWordsPerSentence = 20.8m
        };

        var json = JsonSerializer.Serialize(analysis);
        var input = JsonSerializer.Deserialize<SeoScoreInput>(json);

        Assert.NotNull(input);
        Assert.Equal(200, input.StatusCode);
        Assert.Equal(250, input.MainContentWordCount);
        Assert.Equal(3, input.MainContentParagraphCount);
        Assert.Equal(0, input.RepeatedMainContentParagraphCount);
        Assert.Equal(12, input.MainContentSentenceCount);
        Assert.Equal(2, input.MainContentLongSentenceCount);
        Assert.Equal(20.8m, input.MainContentAverageWordsPerSentence);
        Assert.Single(input.Headings!);
        Assert.Single(input.Images!);

        var result = _service.Score(input);

        Assert.NotNull(result.OverallScore);
        Assert.Equal(
            100m,
            result.Categories.Single(
                item => item.Category == SeoCategory.Images).Score);
    }

    [Fact]
    public void NoIndexDirectiveIsInformationalAndDoesNotReduceTechnicalScore()
    {
        var input = CreateCompleteInput() with
        {
            Robots = "noindex,follow"
        };

        var result = _service.Score(input);

        var technical = result.Categories.Single(
            item => item.Category == SeoCategory.Technical);

        Assert.Equal(100m, technical.Score);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "NOINDEX_DIRECTIVE_DETECTED");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
    }

    [Fact]
    public void MissingStructuredDataIsInformationalAndDoesNotReduceMetadataScore()
    {
        var result = _service.Score(CreateCompleteInput());

        var metadata = result.Categories.Single(
            item => item.Category == SeoCategory.Metadata);

        Assert.Equal(100m, metadata.Score);

        var issue = Assert.Single(
            result.Issues,
            item => item.Code == "STRUCTURED_DATA_NOT_FOUND");

        Assert.Equal(SeoIssueSeverity.Info, issue.Severity);
    }

    [Fact]
    public void RejectsDuplicateRuleCodes()
    {
        var rules = new ISeoRule[]
        {
            new TestRule("DUPLICATE", SeoCategory.Technical, 10m, SeoRuleEvaluation.Pass()),
            new TestRule("duplicate", SeoCategory.Technical, 20m, SeoRuleEvaluation.Pass())
        };

        Assert.Throws<ArgumentException>(() => new SeoScoringService(rules));
    }

    [Fact]
    public void RejectsNegativeRuleWeights()
    {
        var rules = new[]
        {
            new TestRule("NEGATIVE_WEIGHT", SeoCategory.Technical, -1m, SeoRuleEvaluation.Pass())
        };

        Assert.Throws<ArgumentException>(() => new SeoScoringService(rules));
    }

    [Fact]
    public void RejectsOutOfRangeApplicableRuleScores()
    {
        var rules = new[]
        {
            new TestRule(
                "INVALID_SCORE",
                SeoCategory.Technical,
                1m,
                SeoRuleEvaluation.Finding(
                    101m,
                    new SeoIssue(
                        "INVALID_SCORE",
                        SeoCategory.Technical,
                        SeoIssueSeverity.High,
                        "Invalid test score.",
                        "Fix the test rule.")))
        };

        var service = new SeoScoringService(rules);

        Assert.Throws<InvalidOperationException>(
            () => service.Score(new SeoScoreInput()));
    }

    [Fact]
    public void RejectsNonHttpPageUrls()
    {
        var input = CreateCompleteInput() with
        {
            RequestedUrl = "ftp://example.com/page"
        };

        var result = _service.Score(input);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "PAGE_URL_INVALID");
    }

    private static SeoScoreInput CreateCompleteInput()
    {
        return new SeoScoreInput
        {
            RequestedUrl = "https://example.com/page",
            StatusCode = 200,

            Title = "A useful and descriptive page title for search",
            MetaDescription = new string('d', 100),

            CanonicalUrl = "https://example.com/page",
            Robots = "index,follow",
            Language = "en",

            WordCount = 500,
            H1Count = 1,
            H2Count = 1,

            Headings = new[]
            {
                new SeoHeadingInput("H1", "Main topic"),
                new SeoHeadingInput("H2", "Details")
            },

            Links = new[]
            {
                new SeoLinkInput(
                    "https://example.com/about",
                    "About us",
                    "",
                    true,
                    false)
            },

            Images = new[]
            {
                new SeoImageInput(
                    "https://example.com/image.png",
                    "Descriptive image",
                    true)
            },

            StructuredData = Array.Empty<SeoStructuredDataInput>()
        };
    }

    private sealed class TestRule : ISeoRule
    {
        private readonly SeoRuleEvaluation _evaluation;

        public TestRule(
            string code,
            SeoCategory category,
            decimal weight,
            SeoRuleEvaluation evaluation)
        {
            Code = code;
            Category = category;
            Weight = weight;
            _evaluation = evaluation;
        }

        public string Code { get; }
        public SeoCategory Category { get; }
        public decimal Weight { get; }

        public SeoRuleEvaluation Evaluate(SeoScoreInput input)
            => _evaluation;
    }
}
