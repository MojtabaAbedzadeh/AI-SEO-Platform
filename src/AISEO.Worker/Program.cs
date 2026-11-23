using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();

public sealed class Worker(ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("AI SEO background worker started.");
        while (!stoppingToken.IsCancellationRequested)
        {
            // TODO: connect the durable queue processor (Redis-backed) in the next implementation step.
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
