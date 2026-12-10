namespace Backend.Modules.Users.Application;

/// <summary>Identity-independent account data exposed to the administration use case.</summary>
public sealed record AccountSnapshot(
    Guid Id,
    string? FullName,
    string DisplayName,
    string Email,
    IReadOnlyList<string> Roles,
    bool IsActive);

public enum AccountWriteStatus
{
    Success,
    PasswordPolicy,
    Duplicate,
    Invalid,
    NotFound,
    PersistenceFailure
}

public sealed record AccountWriteResult(AccountWriteStatus Status, AccountSnapshot? Account = null);

public sealed record AccountAuditEntry(
    Guid? ActorUserId,
    string ActorName,
    Guid TargetUserId,
    string TargetEmail,
    string TargetName,
    string Action,
    IReadOnlyList<string> RolesBefore,
    IReadOnlyList<string> RolesAfter);

public interface IUserAdministrationTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
}

/// <summary>Persistence boundary for serialized account administration use cases.</summary>
public interface IUserAdministrationStore
{
    Task<IUserAdministrationTransaction> BeginTransactionAsync(CancellationToken ct);
    Task AcquireAdministrationLockAsync(CancellationToken ct);
    Task<bool> IsActiveAdminAsync(Guid userId, CancellationToken ct);
    Task<int> CountActiveAdminsAsync(CancellationToken ct);
    Task<IReadOnlyList<AccountSnapshot>> ListAsync(CancellationToken ct);
    Task<AccountSnapshot?> FindAsync(Guid userId, CancellationToken ct);
    Task<bool> EmailExistsAsync(string email, CancellationToken ct);
    Task<bool> RoleExistsAsync(string role, CancellationToken ct);
    Task<AccountWriteResult> CreateAsync(string fullName, string email, string password, string role, CancellationToken ct);
    Task<AccountWriteResult> UpdateAsync(Guid userId, string fullName, string role, CancellationToken ct);
    Task<AccountWriteResult> SetLockedAsync(Guid userId, bool locked, CancellationToken ct);
    Task<AccountWriteResult> ResetPasswordAsync(Guid userId, string password, CancellationToken ct);
    void StageAudit(AccountAuditEntry audit);
    Task SaveChangesAsync(CancellationToken ct);
}

public sealed class AccountAdministrationForbiddenException : Exception { }
