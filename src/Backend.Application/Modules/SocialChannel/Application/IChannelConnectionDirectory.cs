namespace Backend.Modules.SocialChannel.Application;

public interface IChannelConnectionDirectory
{
    Task<List<Guid>> ListLiveIdsAsync(CancellationToken ct);
    Task<List<Guid>> ListDeadIdsAsync(CancellationToken ct);
}
