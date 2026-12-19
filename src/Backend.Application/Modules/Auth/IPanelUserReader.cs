namespace Backend.Application.Auth;

public interface IPanelUserReader
{
    Task<(bool Exists, bool Locked, string? SecurityStamp, string UserName, string? FullName, IReadOnlyList<string> Roles)?> FindAsync(Guid userId, CancellationToken ct);
}
