using AISEO.Application.SeoScoring.Models;
using AISEO.Application.SeoScoring.Rules;

namespace AISEO.Application.SeoScoring.Services;

public sealed class SeoScoringService
{
    public const string CurrentVersion = "1.1.0";

    private static readonly IReadOnlyDictionary<SeoCategory, int> CategoryWeights =
        new Dictionary<SeoCategory, int>
        {
            [SeoCategory.Technical] = 20,
            [SeoCategory.Metadata] = 25,
            [SeoCategory.ContentQuality] = 20,
            [SeoCategory.Headings] = 15,
            [SeoCategory.Images] = 10,
            [SeoCategory.Links] = 10
        };

    private readonly ISeoRule[] _rules;

    public SeoScoringService(IEnumerable<ISeoRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        _rules = rules.ToArray();

        if (_rules.Any(rule => rule is null))
            throw new ArgumentException("SEO rules cannot contain null entries.", nameof(rules));

        if (_rules.Any(rule => string.IsNullOrWhiteSpace(rule.Code)))
            throw new ArgumentException("SEO rule codes cannot be empty.", nameof(rules));

        if (_rules.Any(rule => !Enum.IsDefined(typeof(SeoCategory), rule.Category)))
            throw new ArgumentException("SEO rules must use a supported category.", nameof(rules));

        if (_rules.Select(rule => rule.Code)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count() != _rules.Length)
        {
            throw new ArgumentException(
                "SEO rule codes must be unique.",
                nameof(rules));
        }

        if (_rules.Any(rule => rule.Weight < 0))
            throw new ArgumentException(
                "SEO rule weights cannot be negative.",
                nameof(rules));
    }

    public static SeoScoringService CreateDefault()
        => new(SeoDefaultRules.Create());

    public SeoScoreResult Score(SeoScoreInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var issues = new List<SeoIssue>();
        var categoryScores = new List<SeoCategoryScore>();

        foreach (var category in Enum.GetValues<SeoCategory>())
        {
            var categoryRules = _rules
                .Where(rule => rule.Category == category)
                .ToArray();

            var evaluations = categoryRules
                .Select(rule => (
                    Rule: rule,
                    Evaluation: rule.Evaluate(input)))
                .ToArray();

            foreach (var item in evaluations)
            {
                var evaluation = item.Evaluation
                    ?? throw new InvalidOperationException(
                        $"Rule {item.Rule.Code} returned a null evaluation.");

                if (evaluation.Issue is not null)
                {
                    if (evaluation.Issue.Category != category)
                    {
                        throw new InvalidOperationException(
                            $"Rule {item.Rule.Code} returned an issue for another category.");
                    }

                    issues.Add(evaluation.Issue);
                }

                if (item.Rule.Weight > 0 &&
                    evaluation.IsApplicable &&
                    (evaluation.Score < 0m || evaluation.Score > 100m))
                {
                    throw new InvalidOperationException(
                        $"Rule {item.Rule.Code} returned an invalid score.");
                }
            }

            var scoringRules = categoryRules
                .Where(rule => rule.Weight > 0)
                .ToArray();

            var applicable = evaluations
                .Where(item => item.Rule.Weight > 0 &&
                               item.Evaluation.IsApplicable)
                .ToArray();

            var totalRuleWeight = scoringRules.Sum(rule => rule.Weight);
            var applicableWeight = applicable.Sum(item => item.Rule.Weight);

            decimal? categoryScore = null;

            if (applicableWeight > 0)
            {
                categoryScore = Math.Round(
                    applicable.Sum(item =>
                        item.Evaluation.Score * item.Rule.Weight) /
                    applicableWeight,
                    1,
                    MidpointRounding.AwayFromZero);
            }

            var categoryWeight = CategoryWeights[category];

            var assessedWeight = totalRuleWeight == 0
                ? 0m
                : Math.Round(
                    categoryWeight * applicableWeight / totalRuleWeight,
                    2,
                    MidpointRounding.AwayFromZero);

            var categoryCoverage = totalRuleWeight == 0
                ? 0
                : (int)Math.Round(
                    applicableWeight / totalRuleWeight * 100m,
                    0,
                    MidpointRounding.AwayFromZero);

            categoryScores.Add(
                new SeoCategoryScore(
                    category,
                    categoryWeight,
                    categoryScore,
                    assessedWeight,
                    applicable.Length,
                    scoringRules.Length,
                    categoryCoverage));
        }

        var assessedCategories = categoryScores
            .Where(category => category.Score.HasValue && category.AssessedWeight > 0)
            .ToArray();

        var totalAssessedWeight = assessedCategories
            .Sum(category => category.AssessedWeight);

        decimal? overallScore = null;

        if (totalAssessedWeight > 0)
        {
            overallScore = Math.Round(
                assessedCategories.Sum(category =>
                    category.Score!.Value * category.AssessedWeight) /
                totalAssessedWeight,
                1,
                MidpointRounding.AwayFromZero);
        }

        var coveragePercent = (int)Math.Clamp(
            Math.Round(
                totalAssessedWeight,
                0,
                MidpointRounding.AwayFromZero),
            0m,
            100m);

        var orderedIssues = issues
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ToArray();

        return new SeoScoreResult(
            overallScore,
            coveragePercent,
            categoryScores,
            orderedIssues,
            CurrentVersion);
    }
}
