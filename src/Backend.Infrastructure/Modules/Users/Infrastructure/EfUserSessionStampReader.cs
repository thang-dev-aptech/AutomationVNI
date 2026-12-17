using Backend.Data;
using Backend.Application.Auth;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Users.Infrastructure;

public sealed class EfUserSessionStampReader(AppDbContext db) : IUserSessionStampReader
{
    public async Task<(bool Exists, bool Locked, string? SecurityStamp)> FindSessionStateAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.LockoutEnd, x.SecurityStamp }).SingleOrDefaultAsync(ct);
        return user is null
            ? (false, false, null)
            : (true, user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow, user.SecurityStamp);
    }
}
