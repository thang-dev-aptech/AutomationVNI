using Backend.Data;
using Backend.Modules.Users;
using Backend.Modules.Users.Application;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.Users.Infrastructure;

public sealed class EfUserAdministrationStore(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    RoleManager<ApplicationRole> roleManager) : IUserAdministrationStore
{
    public async Task<IUserAdministrationTransaction> BeginTransactionAsync(CancellationToken ct)
        => new EfUserAdministrationTransaction(await db.Database.BeginTransactionAsync(ct));

    public Task AcquireAdministrationLockAsync(CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(772019845501)", ct);

    public Task<bool> IsActiveAdminAsync(Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return (from user in db.Users.AsNoTracking()
                join userRole in db.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
                join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                where user.Id == userId && role.NormalizedName == "ADMIN"
                      && (user.LockoutEnd == null || user.LockoutEnd <= now)
                select user.Id).AnyAsync(ct);
    }

    public Task<int> CountActiveAdminsAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return (from user in db.Users.AsNoTracking()
                join userRole in db.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
                join role in db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                where role.NormalizedName == "ADMIN" && (user.LockoutEnd == null || user.LockoutEnd <= now)
                select user.Id).Distinct().CountAsync(ct);
    }

    public async Task<IReadOnlyList<AccountSnapshot>> ListAsync(CancellationToken ct)
    {
        var users = await userManager.Users.AsNoTracking().OrderBy(x => x.Email).ToListAsync(ct);
        var results = new List<AccountSnapshot>(users.Count);
        foreach (var user in users) results.Add(await SnapshotAsync(user, ct));
        return results;
    }

    public async Task<AccountSnapshot?> FindAsync(Guid userId, CancellationToken ct)
    {
        var user = await userManager.Users.FirstOrDefaultAsync(x => x.Id == userId, ct);
        return user is null ? null : await SnapshotAsync(user, ct);
    }

    public async Task<bool> EmailExistsAsync(string email, CancellationToken ct)
        => await userManager.FindByEmailAsync(email) is not null;

    public Task<bool> RoleExistsAsync(string role, CancellationToken ct)
        => roleManager.RoleExistsAsync(role);

    public async Task<AccountWriteResult> CreateAsync(string fullName, string email, string password, string role, CancellationToken ct)
    {
        var user = new ApplicationUser
        {
            UserName = email, Email = email, FullName = fullName, LockoutEnabled = true
        };
        try
        {
            var created = await userManager.CreateAsync(user, password);
            if (!created.Succeeded) return Result(created);
            var assigned = await userManager.AddToRoleAsync(user, role);
            if (!assigned.Succeeded) return Result(assigned);
            return new AccountWriteResult(AccountWriteStatus.Success, await SnapshotAsync(user, ct));
        }
        catch (DbUpdateException)
        {
            return new AccountWriteResult(AccountWriteStatus.PersistenceFailure);
        }
    }

    public async Task<AccountWriteResult> UpdateAsync(Guid userId, string fullName, string role, CancellationToken ct)
    {
        var user = await userManager.Users.FirstOrDefaultAsync(x => x.Id == userId, ct);
        if (user is null) return new AccountWriteResult(AccountWriteStatus.NotFound);
        var roles = await userManager.GetRolesAsync(user);
        var roleChanged = roles.Count != 1 || !string.Equals(roles[0], role, StringComparison.OrdinalIgnoreCase);
        user.FullName = fullName;
        if (roleChanged) user.SecurityStamp = Guid.NewGuid().ToString();
        var update = await userManager.UpdateAsync(user);
        if (!update.Succeeded) return Result(update);
        if (!roleChanged) return new AccountWriteResult(AccountWriteStatus.Success, await SnapshotAsync(user, ct));
        var remove = await userManager.RemoveFromRolesAsync(user, roles);
        if (!remove.Succeeded) return Result(remove);
        var add = await userManager.AddToRoleAsync(user, role);
        return add.Succeeded
            ? new AccountWriteResult(AccountWriteStatus.Success, await SnapshotAsync(user, ct))
            : Result(add);
    }

    public async Task<AccountWriteResult> SetLockedAsync(Guid userId, bool locked, CancellationToken ct)
    {
        var user = await userManager.Users.FirstOrDefaultAsync(x => x.Id == userId, ct);
        if (user is null) return new AccountWriteResult(AccountWriteStatus.NotFound);
        var wasLocked = user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow;
        user.LockoutEnabled = true;
        user.LockoutEnd = locked ? DateTimeOffset.MaxValue : null;
        if (wasLocked != locked) user.SecurityStamp = Guid.NewGuid().ToString();
        var result = await userManager.UpdateAsync(user);
        return result.Succeeded
            ? new AccountWriteResult(AccountWriteStatus.Success, await SnapshotAsync(user, ct))
            : Result(result);
    }

    public async Task<AccountWriteResult> ResetPasswordAsync(Guid userId, string password, CancellationToken ct)
    {
        var user = await userManager.Users.FirstOrDefaultAsync(x => x.Id == userId, ct);
        if (user is null) return new AccountWriteResult(AccountWriteStatus.NotFound);
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, token, password);
        return result.Succeeded ? new AccountWriteResult(AccountWriteStatus.Success) : Result(result);
    }

    public void StageAudit(AccountAuditEntry audit)
        => db.Set<UserManagementAuditModel>().Add(new UserManagementAuditModel
        {
            ActorUserId = audit.ActorUserId,
            ActorName = audit.ActorName,
            TargetUserId = audit.TargetUserId,
            TargetEmail = audit.TargetEmail,
            TargetName = audit.TargetName,
            Action = audit.Action,
            RolesBefore = string.Join(",", audit.RolesBefore),
            RolesAfter = string.Join(",", audit.RolesAfter)
        });

    public Task SaveChangesAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    private async Task<AccountSnapshot> SnapshotAsync(ApplicationUser user, CancellationToken ct)
        => new(user.Id, user.FullName, UsersService.ResolveDisplayName(user), user.Email ?? "",
            (await userManager.GetRolesAsync(user)).ToArray(), UsersService.IsActive(user));

    private static AccountWriteResult Result(IdentityResult result)
    {
        var errors = result.Errors.ToArray();
        if (errors.Any(x => x.Code.Contains("Password", StringComparison.OrdinalIgnoreCase)))
            return new AccountWriteResult(AccountWriteStatus.PasswordPolicy);
        if (errors.Any(x => x.Code.Contains("Duplicate", StringComparison.OrdinalIgnoreCase)))
            return new AccountWriteResult(AccountWriteStatus.Duplicate);
        return new AccountWriteResult(AccountWriteStatus.Invalid);
    }

    private sealed class EfUserAdministrationTransaction(IDbContextTransaction transaction) : IUserAdministrationTransaction
    {
        public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => transaction.RollbackAsync(ct);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
