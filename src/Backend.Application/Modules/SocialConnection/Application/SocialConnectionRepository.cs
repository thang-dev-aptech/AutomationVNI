using Backend.Modules.SocialChannel;
using Backend.Modules.SocialChannel.Application;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared.Repositories;
using Backend.Shared.Repositories.Application;

namespace Backend.Modules.SocialConnection.Application;

public class SocialConnectionRepository(
    ISocialConnectionStore store,
    IUserContext userContext,
    SocialChannelRepository socialChannelRepository)
    : StoredEntityRepository<SocialConnectionModel, ISocialConnectionStore>(store, userContext)
{
    public Task<bool> HasZaloChannelAsync(Guid connectionId, CancellationToken ct = default)
        => socialChannelRepository.HasZaloChannelForConnectionAsync(connectionId, ct);

    public async Task<SocialConnectionModel> UpsertFromMetaAsync(
        string externalUserId,
        string displayName,
        string? avatarUrl,
        string? scopes,
        string? auditUser,
        CancellationToken ct = default)
        => await UpsertFromProviderAsync(
            SocialProvider.Meta, externalUserId, displayName, avatarUrl, scopes, auditUser, ct);

    /// <summary>
    /// Upsert the OAuth connection for a provider. Scoped by (Provider, ExternalUserId) so a Threads
    /// connection never collides with the Meta one — the two providers issue unrelated user ids.
    /// </summary>
    public async Task<SocialConnectionModel> UpsertFromProviderAsync(
        SocialProvider provider,
        string externalUserId,
        string displayName,
        string? avatarUrl,
        string? scopes,
        string? auditUser,
        CancellationToken ct = default)
    {
        var normalizedId = externalUserId.Trim();
        var actor = string.IsNullOrWhiteSpace(auditUser)
            ? $"{provider.ToString().ToLowerInvariant()}-oauth"
            : auditUser.Trim();
        var now = DateTime.UtcNow;

        // Prefer active row; otherwise revive the latest soft-deleted connection for this provider+user
        // so reconnect reuses one SocialConnectionId instead of orphaning old channels.
        var existing = await Store.FindForUpsertAsync(provider, normalizedId, ct);

        if (existing is not null)
        {
            existing.DisplayName = displayName.Trim();
            if (!string.IsNullOrWhiteSpace(avatarUrl))
                existing.AvatarUrl = avatarUrl;
            if (scopes is not null)
                existing.Scopes = scopes;
            existing.LastSyncedAt = now;
            existing.IsActive = true;
            existing.IsDeleted = false;
            existing.DeletedAt = null;
            existing.DeletedBy = null;
            existing.UpdatedAt = now;
            existing.UpdatedBy = actor;
            await Store.SaveAsync(ct);
            return existing;
        }

        var entity = new SocialConnectionModel
        {
            Provider = provider,
            ExternalUserId = normalizedId,
            DisplayName = displayName.Trim(),
            AvatarUrl = avatarUrl,
            Scopes = scopes,
            ConnectedAt = now,
            LastSyncedAt = now,
            IsActive = true
        };

        ApplyCreateAudit(entity);
        entity.CreatedBy = actor;
        if (entity.Id == Guid.Empty)
            entity.Id = Guid.NewGuid();

        Store.Add(entity);
        await Store.SaveAsync(ct);
        return entity;
    }

    public async Task<List<SocialConnectionResponse>> GetWithChannelsAsync(CancellationToken ct = default)
    {
        await socialChannelRepository.CleanupStaleChannelsAsync(ct);

        var connections = await Store.ListActiveAsync(ct);
        var connectionIds = connections.Select(c => c.Id).ToList();
        var channels = await Store.ListActiveChannelsAsync(connectionIds, ct);

        return connections.Select(c =>
        {
            var kids = channels.Where(ch => ch.SocialConnectionId == c.Id).ToList();
            return ToResponse(c, kids);
        }).ToList();
    }

    /// <summary>
    /// Disconnect triggered by a provider webhook (uninstall / data-deletion callback) —
    /// no authenticated user, so the audit actor is passed in explicitly.
    /// </summary>
    public async Task<bool> SoftDisconnectByExternalUserIdAsync(
        SocialProvider provider,
        string externalUserId,
        string auditUser,
        CancellationToken ct = default)
    {
        var normalizedId = externalUserId.Trim();
        var entity = await Store.FindNotDeletedByExternalIdAsync(provider, normalizedId, ct);
        if (entity is null) return false;

        entity.IsActive = false;
        ApplySoftDeleteAudit(entity);
        entity.DeletedBy = auditUser;
        await Store.SaveAsync(ct);

        await socialChannelRepository.SoftDeleteByConnectionAsync(entity.Id, auditUser, ct);
        await socialChannelRepository.CleanupStaleChannelsAsync(ct);
        return true;
    }

    public async Task<bool> SoftDisconnectAsync(Guid id, CancellationToken ct = default)
    {
        if (await socialChannelRepository.HasZaloChannelForConnectionAsync(id, ct)) return false;
        var entity = await GetByIdAsync(id, ct);
        if (entity is null) return false;

        entity.IsActive = false;
        ApplySoftDeleteAudit(entity);
        await Store.SaveAsync(ct);

        await socialChannelRepository.SoftDeleteByConnectionAsync(
            id,
            GetCurrentUserName() ?? "disconnect",
            ct);

        // Self-heal: any leftover pages tied to other dead connections / inactive flags.
        await socialChannelRepository.CleanupStaleChannelsAsync(ct);
        return true;
    }

    public static SocialConnectionResponse ToResponse(
        SocialConnectionModel e,
        IReadOnlyList<SocialChannelModel>? channels = null)
    {
        var kids = channels ?? [];
        return new SocialConnectionResponse
        {
            Id = e.Id,
            Provider = e.Provider,
            ExternalUserId = e.ExternalUserId,
            DisplayName = e.DisplayName,
            AvatarUrl = e.AvatarUrl,
            ConnectedAt = e.ConnectedAt,
            LastSyncedAt = e.LastSyncedAt,
            IsActive = e.IsActive,
            PageCount = kids.Count(c => c.ChannelType == SocialChannelType.Page),
            InstagramCount = kids.Count(c => c.ChannelType == SocialChannelType.Instagram),
            GroupCount = kids.Count(c => c.ChannelType == SocialChannelType.Group),
            ThreadsCount = kids.Count(c => c.ChannelType == SocialChannelType.Threads),
            TikTokCount = kids.Count(c => c.ChannelType == SocialChannelType.TikTok),
            Channels = kids.Select(SocialChannelRepository.ToResponse).ToList()
        };
    }
}
