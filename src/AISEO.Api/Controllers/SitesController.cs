using AISEO.Api.Middleware;
using AISEO.Domain.Entities;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
        var sites = await db.Sites.AsNoTracking()
            .OrderByDescending(x => x.CreatedAt)
            .Take(100)
            .ToListAsync(ct);

        return Ok(new { data = sites });
    }

    public sealed record CreateSiteRequest(string Name, string Url, string CmsType = "wordpress");

    [HttpPost]
    public async Task<IActionResult> Create(CreateSiteRequest request, CancellationToken ct)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            ModelState.AddModelError("url", "A valid HTTP or HTTPS URL is required.");
            return ValidationProblem(ModelState);
        }

        var domain = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            ? uri.Host[4..].ToLowerInvariant()
            : uri.Host.ToLowerInvariant();

        var site = new Site
        {
            TenantId = tenantContext.TenantId
                ?? throw new InvalidOperationException("Tenant context is missing."),
            Name = request.Name.Trim(),
            CanonicalUrl = request.Url.TrimEnd('/'),
            NormalizedDomain = domain,
            CmsType = request.CmsType,
            Status = "pending"
        };

        db.Sites.Add(site);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(List), new { id = site.Id }, new { data = site });
    }
}
