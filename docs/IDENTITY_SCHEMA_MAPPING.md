# Identity Schema Mapping

- `ApplicationUser : IdentityUser<Guid>` maps to `AspNetUsers`.
- `TenantMembership.UserId` references `AspNetUsers.Id`.
- `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, and `AspNetUserTokens` are created.
- Custom user fields: `DisplayName`, `Status`, `CreatedAt`, `UpdatedAt`.

Do not create a second independent `users` table alongside ASP.NET Identity.
