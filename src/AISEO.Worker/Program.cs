using AISEO.Application.SeoScoring.Services;
using AISEO.Crawler.Http;
using AISEO.Crawler.Parsing;
using AISEO.Crawler.Robots;
using AISEO.Crawler.Sitemaps;
using AISEO.Crawler.Security;
using AISEO.Infrastructure.Persistence;
using AISEO.Worker;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:DefaultConnection must be configured for the AI SEO worker.");

builder.Services.AddScoped<TenantContext>();
builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.Configure<CrawlWorkerOptions>(
    builder.Configuration.GetSection(CrawlWorkerOptions.SectionName));

builder.Services.AddSingleton<IDnsResolver, SystemDnsResolver>();
builder.Services.AddSingleton<CrawlTargetValidator>();
builder.Services.AddSingleton<IPinnedHttpMessageHandlerFactory, PinnedSocketsHttpMessageHandlerFactory>();
builder.Services.AddSingleton(sp =>
{
    var crawlOptions = builder.Configuration.GetSection(CrawlWorkerOptions.SectionName).Get<CrawlWorkerOptions>()
        ?? new CrawlWorkerOptions();
    return new CrawlerFetchOptions { UserAgent = crawlOptions.UserAgent };
});
builder.Services.AddSingleton<SafeCrawlerHttpClient>();
builder.Services.AddSingleton<HtmlPageParser>();
builder.Services.AddSingleton<RobotsTxtParser>();
builder.Services.AddSingleton(sp =>
    builder.Configuration.GetSection("RobotsTxt").Get<RobotsTxtOptions>() ?? new RobotsTxtOptions());
builder.Services.AddSingleton<RobotsTxtService>();
builder.Services.AddSingleton<SitemapXmlParser>();
builder.Services.AddSingleton(sp =>
    builder.Configuration.GetSection("SitemapDiscovery").Get<SitemapDiscoveryOptions>() ?? new SitemapDiscoveryOptions());
builder.Services.AddSingleton<SitemapDiscoveryService>();
builder.Services.AddSingleton(SeoScoringService.CreateDefault());
builder.Services.AddHostedService<DurableCrawlWorker>();

await builder.Build().RunAsync();
