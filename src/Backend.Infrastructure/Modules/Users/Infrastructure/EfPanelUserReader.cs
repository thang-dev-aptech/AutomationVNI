using Backend.Application.Auth;
using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Users.Infrastructure;

public sealed class EfPanelUserReader(AppDbContext db) : IPanelUserReader
{
    public async Task<(bool Exists, bool Locked, string? SecurityStamp, string UserName, string? FullName, IReadOnlyList<string> Roles)?> FindAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.LockoutEnd, x.SecurityStamp, x.UserName, x.Email, x.FullName }).SingleOrDefaultAsync(ct);
        if (user is null) return null;
        var roles = await (from ur in db.UserRoles.AsNoTracking()
                           join role in db.Roles.AsNoTracking() on ur.RoleId equals role.Id
                           where ur.UserId == userId && role.Name != null
                           select role.Name!).ToListAsync(ct);
        return (true, user.LockoutEnd > DateTimeOffset.UtcNow, user.SecurityStamp,
            user.UserName ?? user.Email ?? string.Empty, user.FullName, roles);
    }
}
