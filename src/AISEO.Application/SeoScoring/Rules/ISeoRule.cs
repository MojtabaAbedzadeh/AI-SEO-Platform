using AISEO.Application.SeoScoring.Models;

namespace AISEO.Application.SeoScoring.Rules;

public interface ISeoRule
{
    string Code { get; }
    SeoCategory Category { get; }
    decimal Weight { get; }

    SeoRuleEvaluation Evaluate(SeoScoreInput input);
}

public sealed record SeoRuleEvaluation(
    bool IsApplicable,
    decimal Score,
    SeoIssue? Issue)
{
    public static SeoRuleEvaluation NotApplicable(SeoIssue? issue = null)
        => new(false, 0m, issue);

    public static SeoRuleEvaluation Pass()
        => new(true, 100m, null);

    public static SeoRuleEvaluation Finding(
        decimal score,
        SeoIssue issue)
        => new(true, score, issue);
}
