namespace AISEO.Crawler.Robots;

public sealed record RobotsTxtOptions
{
    public int MaxResponseBytes { get; init; } = 512 * 1024;
    public int CacheMinutes { get; init; } = 10;
    public int FailureCacheMinutes { get; init; } = 2;

    public void Validate()
    {
        if (MaxResponseBytes is < 1 or > 2 * 1024 * 1024)
            throw new InvalidOperationException("RobotsTxt:MaxResponseBytes must be between 1 byte and 2 MiB.");
        if (CacheMinutes is < 1 or > 1440)
            throw new InvalidOperationException("RobotsTxt:CacheMinutes must be between 1 and 1440.");
        if (FailureCacheMinutes is < 1 or > 60)
            throw new InvalidOperationException("RobotsTxt:FailureCacheMinutes must be between 1 and 60.");
    }
}
