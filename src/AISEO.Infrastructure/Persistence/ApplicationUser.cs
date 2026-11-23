using Microsoft.AspNetCore.Identity;

namespace AISEO.Infrastructure.Persistence;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
}
