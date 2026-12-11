namespace Backend.Application.Auth;

public interface IUserSessionStampReader
{
    Task<(bool Exists, bool Locked, string? SecurityStamp)> FindSessionStateAsync(Guid userId, CancellationToken ct);
}
