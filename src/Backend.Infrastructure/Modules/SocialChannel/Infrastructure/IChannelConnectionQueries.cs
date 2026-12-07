namespace Backend.Modules.SocialChannel.Infrastructure;

// Allows Infrastructure to compose connection IDs into the channel query on the same context.
internal interface IChannelConnectionQueries
{
    IQueryable<Guid> QueryLiveIds();
    IQueryable<Guid> QueryOwnedIds(string userName);
}
