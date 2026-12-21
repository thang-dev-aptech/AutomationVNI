using Backend.Shared;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Data;

public static class IdentitySeeder
{
    public const string LegacyViewerRole = "Viewer";
    public static readonly string[] DefaultRoles = ["Admin", "ContentManager", "Reviewer"];

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var settings = scope.ServiceProvider.GetRequiredService<IOptions<SeedSettings>>().Value;

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(772019845501)");
        foreach (var role in DefaultRoles)
            if (!await roles.RoleExistsAsync(role))
                EnsureSucceeded(await roles.CreateAsync(new ApplicationRole { Name = role }));

        await SeedAdminAsync(users, settings.AdminEmail, settings.AdminPassword);
        await RetireViewerRoleAsync(roles, users, settings.ReviewerEmail);
        await transaction.CommitAsync();
    }

    private static async Task RetireViewerRoleAsync(RoleManager<ApplicationRole> roles,
        UserManager<ApplicationUser> users, string? demoEmail)
    {
        var legacyRole = await roles.FindByNameAsync(LegacyViewerRole);
        if (legacyRole is null) return;
        var normalizedDemoEmail = string.IsNullOrWhiteSpace(demoEmail) ? null : users.NormalizeEmail(demoEmail.Trim());
        foreach (var user in await users.GetUsersInRoleAsync(LegacyViewerRole))
        {
            if (normalizedDemoEmail is not null && user.NormalizedEmail == normalizedDemoEmail)
            {
                var currentRoles = await users.GetRolesAsync(user);
                EnsureSucceeded(await users.RemoveFromRolesAsync(user, currentRoles));
                EnsureSucceeded(await users.SetLockoutEnabledAsync(user, true));
                EnsureSucceeded(await users.SetLockoutEndDateAsync(user, DateTimeOffset.MaxValue));
            }
            else
            {
                if (!await users.IsInRoleAsync(user, "Reviewer"))
                    EnsureSucceeded(await users.AddToRoleAsync(user, "Reviewer"));
                EnsureSucceeded(await users.RemoveFromRoleAsync(user, LegacyViewerRole));
            }
            EnsureSucceeded(await users.UpdateSecurityStampAsync(user));
        }
        EnsureSucceeded(await roles.DeleteAsync(legacyRole));
    }

    private static async Task SeedAdminAsync(UserManager<ApplicationUser> users, string? email, string? password)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;
        email = email.Trim();
        if (await users.FindByEmailAsync(email) is not null) return;
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email, EmailConfirmed = true };
        EnsureSucceeded(await users.CreateAsync(user, password));
        EnsureSucceeded(await users.AddToRoleAsync(user, "Admin"));
    }

    private static void EnsureSucceeded(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Identity seeding failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
    }
}
