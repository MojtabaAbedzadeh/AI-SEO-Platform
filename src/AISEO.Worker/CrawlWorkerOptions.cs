namespace AISEO.Worker;

public sealed class CrawlWorkerOptions
{
    public const string SectionName = "CrawlWorker";

    public int PollIntervalSeconds { get; set; } = 3;
    public int LeaseDurationSeconds { get; set; } = 120;
    public int MaxAttempts { get; set; } = 5;
    public int MaxDepth { get; set; } = 5;
    public int MaxPagesPerSite { get; set; } = 500;
    public string UserAgent { get; set; } = "AISEO-Crawler";

    public void Validate()
    {
        if (PollIntervalSeconds is < 1 or > 60)
            throw new InvalidOperationException("CrawlWorker:PollIntervalSeconds must be between 1 and 60.");
        if (LeaseDurationSeconds is < 30 or > 600)
            throw new InvalidOperationException("CrawlWorker:LeaseDurationSeconds must be between 30 and 600.");
        if (MaxAttempts is < 1 or > 20)
            throw new InvalidOperationException("CrawlWorker:MaxAttempts must be between 1 and 20.");
        if (MaxDepth is < 0 or > 20)
            throw new InvalidOperationException("CrawlWorker:MaxDepth must be between 0 and 20.");
        if (MaxPagesPerSite is < 1 or > 100_000)
            throw new InvalidOperationException("CrawlWorker:MaxPagesPerSite must be between 1 and 100000.");
        if (string.IsNullOrWhiteSpace(UserAgent) || UserAgent.Length > 100 ||
            UserAgent.Any(character =>
                !char.IsLetterOrDigit(character) && character is not ('-' or '_' or '.')))
            throw new InvalidOperationException("CrawlWorker:UserAgent must be a 1-100 character product token.");
    }
}
