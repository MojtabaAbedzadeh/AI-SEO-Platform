using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AISEO.Domain.Entities;
using AISEO.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace AISEO.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    AppDbContext db,
    IConfiguration configuration,
    IWebHostEnvironment environment) : ControllerBase
{
    public sealed record RegisterRequest(
        [property: Required, StringLength(180, MinimumLength = 2)]
        string DisplayName,
        [property: Required, EmailAddress, StringLength(256)]
        string Email,
        [property: Required, StringLength(180, MinimumLength = 2)]
        string WorkspaceName,
        [property: Required, StringLength(128, MinimumLength = 12)]
        string Password);

    public sealed record LoginRequest(
        [property: Required, EmailAddress, StringLength(256)]
        string Email,
        [property: Required, StringLength(128, MinimumLength = 1)]
        string Password);

    private sealed record TenantSummary(
        Guid Id,
        string Name,
        string Slug,
        string Role);

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Register(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = new
                {
                    code = "EMAIL_VERIFICATION_NOT_CONFIGURED",
                    message = "Public registration is disabled until an email verification provider is configured."
                }
            });
        }

        var email = request.Email.Trim();
        var existingUser = await userManager.FindByEmailAsync(email);

        if (existingUser is not null)
        {
            return Conflict(new
            {
                error = new
                {
                    code = "ACCOUNT_EXISTS",
                    message = "An account with this email address already exists."
                }
            });
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            DisplayName = request.DisplayName.Trim(),
            Status = "active",
            LockoutEnabled = true
        };

        var createUserResult = await userManager.CreateAsync(user, request.Password);

        if (!createUserResult.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken);

            return BadRequest(new
            {
                error = new
                {
                    code = "REGISTRATION_INVALID",
                    message = "The account could not be created.",
                    details = createUserResult.Errors.Select(x => new
                    {
                        x.Code,
                        x.Description
                    })
                }
            });
        }

        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            TenantType = "customer",
            Name = request.WorkspaceName.Trim(),
            Slug = $"ws-{Guid.NewGuid():N}",
            Status = "active",
            Locale = "fa-IR",
            TimeZone = "Asia/Tehran"
        };

        var membership = new TenantMembership
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = user.Id,
            Role = "owner",
            Status = "active"
        };

        db.Tenants.Add(tenant);
        db.TenantMemberships.Add(membership);

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var tenants = new[]
        {
            new TenantSummary(tenant.Id, tenant.Name, tenant.Slug, membership.Role)
        };

        return Ok(CreateAuthResponse(user, tenants));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Login(
        LoginRequest request,
        CancellationToken cancellationToken)
    {
        var user = await userManager.FindByEmailAsync(request.Email.Trim());

        // Use the same response for unknown users and invalid passwords.
        if (user is null || user.Status != "active")
        {
            return Unauthorized(new
            {
                error = new
                {
                    code = "INVALID_CREDENTIALS",
                    message = "Email or password is incorrect."
                }
            });
        }

        var signInResult = await signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);

        if (!signInResult.Succeeded)
        {
            return Unauthorized(new
            {
                error = new
                {
                    code = signInResult.IsLockedOut
                        ? "ACCOUNT_LOCKED"
                        : "INVALID_CREDENTIALS",
                    message = signInResult.IsLockedOut
                        ? "The account is temporarily locked. Try again later."
                        : "Email or password is incorrect."
                }
            });
        }

        var tenants = await GetActiveTenantsAsync(user.Id, cancellationToken);
        return Ok(CreateAuthResponse(user, tenants));
    }

    [HttpGet("me")]
    [Authorize]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var rawUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
                        ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (!Guid.TryParse(rawUserId, out var userId))
            return Unauthorized();

        var user = await userManager.FindByIdAsync(userId.ToString());

        if (user is null || user.Status != "active")
            return Unauthorized();

        var tenants = await GetActiveTenantsAsync(user.Id, cancellationToken);

        return Ok(new
        {
            data = new
            {
                user.Id,
                user.Email,
                user.DisplayName,
                tenants
            }
        });
    }

    private async Task<IReadOnlyList<TenantSummary>> GetActiveTenantsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return await (
            from membership in db.TenantMemberships.AsNoTracking()
            join tenant in db.Tenants.AsNoTracking()
                on membership.TenantId equals tenant.Id
            where membership.UserId == userId
                  && membership.Status == "active"
                  && tenant.Status == "active"
            orderby tenant.Name
            select new TenantSummary(
                tenant.Id,
                tenant.Name,
                tenant.Slug,
                membership.Role)
        ).ToListAsync(cancellationToken);
    }

    private object CreateAuthResponse(
        ApplicationUser user,
        IReadOnlyList<TenantSummary> tenants)
    {
        var issuer = configuration["Jwt:Issuer"]
            ?? throw new InvalidOperationException("Jwt:Issuer is not configured.");

        var audience = configuration["Jwt:Audience"]
            ?? throw new InvalidOperationException("Jwt:Audience is not configured.");

        var signingKey = configuration["Jwt:SigningKey"]
            ?? throw new InvalidOperationException("Jwt:SigningKey is not configured.");

        var lifetimeMinutes = int.TryParse(
            configuration["Jwt:AccessTokenMinutes"],
            out var configuredMinutes)
            ? Math.Clamp(configuredMinutes, 5, 120)
            : 30;

        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(lifetimeMinutes);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new(ClaimTypes.Name, user.DisplayName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            notBefore: now,
            expires: expiresAt,
            signingCredentials: credentials);

        var accessToken = new JwtSecurityTokenHandler().WriteToken(token);

        return new
        {
            data = new
            {
                accessToken,
                tokenType = "Bearer",
                expiresAtUtc = expiresAt,
                user = new
                {
                    user.Id,
                    user.Email,
                    user.DisplayName
                },
                tenants
            }
        };
    }
}
