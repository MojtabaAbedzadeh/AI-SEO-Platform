using System.ComponentModel.DataAnnotations;
using AISEO.Api.Middleware;
using AISEO.Domain.Entities;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AISEO.Api.Controllers;

[ApiController]
[Authorize]
[TenantScoped]
[Route("api/v1/sites")]
public sealed class SitesController(AppDbContext db, TenantContext tenantContext) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        await ActivateSitesWithCompletedCrawlsAsync(ct);

        var sites = await db.Sites.AsNoTracking()
            .Where(x => x.Status != "archived")
            .OrderByDescending(x => x.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        return Ok(new { data = sites });
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        await ActivateSitesWithCompletedCrawlsAsync(ct);

        var site = await db.Sites.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.Status != "archived", ct);

        return site is null
            ? NotFound(new { error = new { code = "SITE_NOT_FOUND", message = "The requested site was not found." } })
            : Ok(new { data = site });
    }

    public sealed record CreateSiteRequest(
        [Required, StringLength(180, MinimumLength = 2)] string Name,
        [Required, StringLength(2048)] string Url,
        [Required, StringLength(40)] string CmsType = "wordpress");

    public sealed record UpdateSiteRequest(
        [Required, StringLength(180, MinimumLength = 2)] string Name);

    [HttpPost]
    public async Task<IActionResult> Create(CreateSiteRequest request, CancellationToken ct)
    {
        if (!TryNormalizeUrl(request.Url, out var canonicalUrl, out var domain))
        {
            ModelState.AddModelError("url", "A valid HTTP or HTTPS URL is required.");
            return ValidationProblem(ModelState);
        }

        if (!string.Equals(request.CmsType, "wordpress", StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError("cmsType", "Only WordPress sites are currently supported.");
            return ValidationProblem(ModelState);
        }

        var site = new Site
        {
            TenantId = tenantContext.TenantId
                ?? throw new InvalidOperationException("Tenant context is missing."),
            Name = request.Name.Trim(),
            CanonicalUrl = canonicalUrl,
            NormalizedDomain = domain,
            CmsType = "wordpress",
            Status = "pending"
        };

        db.Sites.Add(site);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetById), new { id = site.Id }, new { data = site });
    }

    [HttpPost("{id:guid}/crawl")]
    public async Task<IActionResult> StartCrawl(Guid id, CancellationToken ct)
    {
        var site = await db.Sites
            .FirstOrDefaultAsync(x => x.Id == id && x.Status != "archived", ct);

        if (site is null)
        {
            return NotFound(new
            {
                error = new
                {
                    code = "SITE_NOT_FOUND",
                    message = "The requested site was not found."
                }
            });
        }

        if (!Uri.TryCreate(site.CanonicalUrl, UriKind.Absolute, out var startUri))
        {
            return Conflict(new
            {
                error = new
                {
                    code = "SITE_URL_INVALID",
                    message = "The configured site URL is invalid."
                }
            });
        }

        var existingRun = await db.CrawlRuns.AsNoTracking()
            .Where(run =>
                run.SiteId == site.Id &&
                (run.Status == "queued" || run.Status == "running"))
            .OrderByDescending(run => run.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (existingRun is not null)
        {
            var activeEntry = await db.CrawlQueueEntries.AsNoTracking()
                .Where(entry =>
                    entry.SiteId == site.Id &&
                    entry.CrawlRunId == existingRun.Id &&
                    (entry.Status == "pending" || entry.Status == "leased"))
                .OrderBy(entry => entry.CreatedAt)
                .FirstOrDefaultAsync(ct);

            return Accepted(new
            {
                data = new
                {
                    crawlRunId = existingRun.Id,
                    crawlQueueEntryId = activeEntry?.Id,
                    status = existingRun.Status,
                    duplicate = true
                }
            });
        }

        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Tenant context is missing.");

        var run = new CrawlRun
        {
            TenantId = tenantId,
            SiteId = site.Id,
            Status = "queued",
            CreatedAt = DateTimeOffset.UtcNow
        };

        var entry = new CrawlQueueEntry
        {
            TenantId = tenantId,
            SiteId = site.Id,
            CrawlRunId = run.Id,
            Url = startUri.AbsoluteUri,
            NormalizedUrl = NormalizeCrawlUrl(startUri),
            Depth = 0,
            Status = "pending",
            AvailableAt = DateTimeOffset.UtcNow
        };

        db.CrawlRuns.Add(run);
        db.CrawlQueueEntries.Add(entry);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (
            exception.InnerException is SqlException sqlException &&
            (sqlException.Number is 2601 or 2627) &&
            sqlException.Message.Contains(
                "UX_crawl_runs_one_active_per_site",
                StringComparison.OrdinalIgnoreCase))
        {
            // The filtered unique index is the final guard against concurrent
            // crawl requests for the same site. Return the winning run instead
            // of creating duplicate active executions.
            var concurrentRun = await db.CrawlRuns.AsNoTracking()
                .Where(existing =>
                    existing.SiteId == site.Id &&
                    (existing.Status == "queued" || existing.Status == "running"))
                .OrderByDescending(existing => existing.CreatedAt)
                .FirstOrDefaultAsync(ct);

            if (concurrentRun is null)
                throw;

            var concurrentEntry = await db.CrawlQueueEntries.AsNoTracking()
                .Where(queue =>
                    queue.SiteId == site.Id &&
                    queue.CrawlRunId == concurrentRun.Id &&
                    (queue.Status == "pending" || queue.Status == "leased"))
                .OrderBy(queue => queue.CreatedAt)
                .FirstOrDefaultAsync(ct);

            return Accepted(new
            {
                data = new
                {
                    crawlRunId = concurrentRun.Id,
                    crawlQueueEntryId = concurrentEntry?.Id,
                    status = concurrentRun.Status,
                    duplicate = true
                }
            });
        }

        return Accepted(new
        {
            data = new
            {
                crawlRunId = run.Id,
                crawlQueueEntryId = entry.Id,
                status = run.Status,
                duplicate = false
            }
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(
        Guid id,
        UpdateSiteRequest request,
        CancellationToken ct)
    {
        var site = await db.Sites
            .FirstOrDefaultAsync(x => x.Id == id && x.Status != "archived", ct);

        if (site is null)
        {
            return NotFound(new
            {
                error = new
                {
                    code = "SITE_NOT_FOUND",
                    message = "The requested site was not found."
                }
            });
        }

        site.Name = request.Name.Trim();
        await db.SaveChangesAsync(ct);

        return Ok(new { data = site });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        var site = await db.Sites
            .FirstOrDefaultAsync(x => x.Id == id && x.Status != "archived", ct);

        if (site is null)
        {
            return NotFound(new
            {
                error = new
                {
                    code = "SITE_NOT_FOUND",
                    message = "The requested site was not found."
                }
            });
        }

        // Soft-delete preserves license and audit relationships.
        site.Status = "archived";
        await db.SaveChangesAsync(ct);

        return NoContent();
    }

    private async Task ActivateSitesWithCompletedCrawlsAsync(CancellationToken ct)
    {
        // Backfill sites created before the worker began synchronizing site status.
        // A completed queue item is only marked after its page result is persisted.
        await db.Sites
            .Where(site => site.Status == "pending" &&
                db.CrawlQueueEntries.Any(entry =>
                    entry.SiteId == site.Id && entry.Status == "completed"))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(site => site.Status, "active"),
                ct);
    }

    private static string NormalizeCrawlUrl(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        if ((builder.Scheme == Uri.UriSchemeHttp && builder.Port == 80) ||
            (builder.Scheme == Uri.UriSchemeHttps && builder.Port == 443))
        {
            builder.Port = -1;
        }

        return builder.Uri.AbsoluteUri;
    }

    private static bool TryNormalizeUrl(
        string value,
        out string canonicalUrl,
        out string normalizedDomain)
    {
        canonicalUrl = string.Empty;
        normalizedDomain = string.Empty;

        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrWhiteSpace(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        normalizedDomain = host.StartsWith("www.", StringComparison.Ordinal)
            ? host[4..]
            : host;

        canonicalUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (canonicalUrl.Length == 0)
            canonicalUrl = $"{uri.Scheme}://{uri.Authority}";

        return true;
    }
}
