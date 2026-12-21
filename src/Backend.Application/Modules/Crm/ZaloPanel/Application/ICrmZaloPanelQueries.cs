namespace Backend.Modules.Crm.ZaloPanel.Application;

public interface ICrmZaloPanelQueries
{
    Task<bool> OwnsAsync(Guid channelId, Guid customerId, CancellationToken ct);
}
