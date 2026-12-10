using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.SocialChannel.Application;

public class SocialChannelRepository(
    ISocialChannelStore store,
    IChannelConnectionDirectory connections,
    IUserContext userContext)
    : StoredEntityRepository<SocialChannelModel, ISocialChannelStore>(store, userContext)
{
    public Task<bool> HasZaloChannelForConnectionAsync(Guid connectionId, CancellationToken ct = default)
        => Store.HasZaloChannelForConnectionAsync(connectionId, ct);

    /// <summary>
    /// Kênh dùng được để chọn đăng bài: đang active, chưa xóa, và thuộc connection Meta còn sống
    /// (hoặc kênh thủ công không gắn connection). Page của tài khoản đã disconnect không còn hiện.
    /// </summary>
    public override async Task<List<SocialChannelModel>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await CleanupStaleChannelsAsync(cancellationToken);

        var liveConnectionIds = await connections.ListLiveIdsAsync(cancellationToken);
        return await Store.ListAvailableAsync(liveConnectionIds, cancellationToken);
    }

    public async Task<PagedResult<SocialChannelResponse>> FilterAsync(
        SocialChannelFilterRequest request, CancellationToken ct = default)
    {
        await CleanupStaleChannelsAsync(ct);

        var liveConnectionIds = await connections.ListLiveIdsAsync(ct);
        var paged = await Store.FilterAvailableAsync(liveConnectionIds, request, ct);
        return new PagedResult<SocialChannelResponse>
        {
            Items = paged.Items.Select(ToResponse).ToList(),
            Total = paged.Total,
            Index = paged.Index,
            Size = paged.Size
        };
    }

    public Task<SocialChannelModel> CreateAsync(
        CreateSocialChannelRequest request, CancellationToken ct = default)
    {
        var channelType = request.ChannelType;
        if (channelType == default)
        {
            channelType = request.Platform switch
            {
                SocialPlatform.Instagram => SocialChannelType.Instagram,
                SocialPlatform.Threads => SocialChannelType.Threads,
                _ => SocialChannelType.Page
            };
        }

        var entity = new SocialChannelModel
        {
            Platform = request.Platform,
            ChannelType = channelType,
            PageName = request.PageName.Trim(),
            ExternalPageId = request.ExternalPageId.Trim(),
            AccessToken = request.AccessToken,
            RefreshToken = request.RefreshToken,
            TokenExpiresAt = request.TokenExpiresAt,
            SocialConnectionId = request.SocialConnectionId,
            IsActive = true
        };

        return base.CreateAsync(entity, ct);
    }

    public async Task<SocialChannelModel?> UpdateAsync(
        Guid id, UpdateSocialChannelRequest request, CancellationToken ct = default)
    {
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return null;

        if (request.PageName is not null) entity.PageName = request.PageName.Trim();
        if (request.AccessToken is not null) entity.AccessToken = request.AccessToken;
        if (request.RefreshToken is not null) entity.RefreshToken = request.RefreshToken;
        if (request.TokenExpiresAt.HasValue) entity.TokenExpiresAt = request.TokenExpiresAt;
        if (request.IsActive.HasValue) entity.IsActive = request.IsActive.Value;

        ApplyUpdateAudit(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public async Task<SocialChannelModel> UpsertFromMetaAsync(
        SocialPlatform platform,
        SocialChannelType channelType,
        string externalPageId,
        string pageName,
        string accessToken,
        DateTime? tokenExpiresAt,
        Guid socialConnectionId,
        string? extraJson,
        string? auditUser,
        CancellationToken ct = default,
        // Meta/Threads chưa cần lưu refresh token riêng nên tham số này để cuối, optional —
        // không phá lời gọi cũ. TikTok truyền vào bằng named argument.
        string? refreshToken = null)
    {
        var normalizedId = externalPageId.Trim();
        var actor = string.IsNullOrWhiteSpace(auditUser) ? "meta-oauth" : auditUser.Trim();

        // Include soft-deleted rows so a previously pruned page can be revived on re-sync
        // instead of creating a duplicate.
        var existing = await Store.FindByExternalIdAsync(platform, normalizedId, ct);

        if (existing is not null)
        {
            existing.PageName = pageName.Trim();
            existing.AccessToken = accessToken;
            existing.TokenExpiresAt = tokenExpiresAt;
            existing.ChannelType = channelType;
            existing.SocialConnectionId = socialConnectionId;
            existing.IsActive = true;
            existing.IsDeleted = false;
            existing.DeletedAt = null;
            existing.DeletedBy = null;
            if (extraJson is not null)
                existing.ExtraJson = extraJson;
            if (refreshToken is not null)
                existing.RefreshToken = refreshToken;
            existing.UpdatedAt = DateTime.UtcNow;
            existing.UpdatedBy = actor;
            await Store.SaveAsync(ct);
            return existing;
        }

        var entity = new SocialChannelModel
        {
            Platform = platform,
            ChannelType = channelType,
            PageName = pageName.Trim(),
            ExternalPageId = normalizedId,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            TokenExpiresAt = tokenExpiresAt,
            SocialConnectionId = socialConnectionId,
            IsActive = true,
            ExtraJson = extraJson
        };

        ApplyCreateAudit(entity);
        entity.CreatedBy = actor;
        if (entity.Id == Guid.Empty)
            entity.Id = Guid.NewGuid();

        Store.Add(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    /// <summary>
    /// Soft-delete Meta channels under a connection that are no longer returned by Graph
    /// (page deleted, permission revoked, IG unlinked, etc.). Clears tokens for safety.
    /// </summary>
    public async Task<int> SoftDeleteMissingFromMetaAsync(
        Guid socialConnectionId,
        IReadOnlyCollection<(SocialPlatform Platform, string ExternalPageId)> keepKeys,
        string? auditUser,
        CancellationToken ct = default)
    {
        var actor = string.IsNullOrWhiteSpace(auditUser) ? "meta-oauth" : auditUser.Trim();
        var keep = keepKeys
            .Select(k => (k.Platform, ExternalPageId: k.ExternalPageId.Trim()))
            .ToHashSet();

        var existing = await Store.ListNotDeletedByConnectionAsync(socialConnectionId, ct);

        var removed = 0;
        var now = DateTime.UtcNow;
        foreach (var ch in existing)
        {
            if (keep.Contains((ch.Platform, ch.ExternalPageId)))
                continue;

            MarkChannelRemoved(ch, actor, now);
            removed++;
        }

        if (removed > 0)
            await Store.SaveAsync(ct);

        return removed;
    }

    public async Task SoftDeleteByConnectionAsync(
        Guid socialConnectionId,
        string? auditUser,
        CancellationToken ct = default)
    {
        var actor = string.IsNullOrWhiteSpace(auditUser)
            ? GetCurrentUserName() ?? "disconnect"
            : auditUser.Trim();

        // Include inactive-but-not-deleted rows left by older disconnect logic.
        var channels = await Store.ListNotDeletedByConnectionAsync(socialConnectionId, ct);

        if (channels.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var ch in channels)
            MarkChannelRemoved(ch, actor, now);

        await Store.SaveAsync(ct);
    }

    /// <summary>
    /// Soft-delete channels that should no longer appear in pickers:
    /// inactive, or linked to a disconnected/deleted Meta account.
    /// </summary>
    public async Task<int> CleanupStaleChannelsAsync(CancellationToken ct = default)
    {
        var deadConnectionIds = await connections.ListDeadIdsAsync(ct);
        var stale = await Store.ListStaleAsync(deadConnectionIds, ct);

        if (stale.Count == 0) return 0;

        var now = DateTime.UtcNow;
        const string actor = "stale-channel-cleanup";
        foreach (var ch in stale)
            MarkChannelRemoved(ch, actor, now);

        await Store.SaveAsync(ct);
        return stale.Count;
    }

    private static void MarkChannelRemoved(SocialChannelModel ch, string actor, DateTime now)
    {
        ch.IsActive = false;
        ch.AccessToken = string.Empty;
        ch.RefreshToken = null;
        ch.TokenExpiresAt = null;
        ch.IsDeleted = true;
        ch.DeletedAt = now;
        ch.DeletedBy = actor;
        ch.UpdatedAt = now;
        ch.UpdatedBy = actor;
    }

    public Task<List<SocialChannelModel>> GetOrphansAsync(CancellationToken ct = default)
        => Store.ListOrphansAsync(ct);

    public static SocialChannelResponse ToResponse(SocialChannelModel e) => new()
    {
        Id = e.Id,
        Platform = e.Platform,
        ChannelType = e.ChannelType,
        PageName = e.PageName,
        ExternalPageId = e.ExternalPageId,
        SocialConnectionId = e.SocialConnectionId,
        ExtraJson = e.ExtraJson,
        TokenExpiresAt = e.TokenExpiresAt,
        IsActive = e.IsActive,
        CreatedAt = e.CreatedAt
    };
}
