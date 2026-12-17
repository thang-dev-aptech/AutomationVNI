using System.Text.Json;

namespace Backend.Modules.Crm.Assignment.Application;

public interface IAutoAssignStore
{
    Task<bool> UserExistsAsync(Guid id, CancellationToken ct);
    Task<CrmAutoAssignSettingsModel> EnsureSettingsAsync(CancellationToken ct);
    Task ReloadSettingsAsync(CrmAutoAssignSettingsModel settings, CancellationToken ct);
    Task SaveChangesAsync(CancellationToken ct);
    Task<IAutoAssignTransaction> BeginTransactionAsync(CancellationToken ct);
    Task<(bool IsEnabled, int NextIndex, string AssigneeUserIdsJson)> ReadLiveSettingsAsync(CancellationToken ct);
    Task<(Guid Id, string DisplayName)?> FindActiveUserAsync(Guid id, CancellationToken ct);
    Task<bool> ClaimNextAsync(int current, string ids, int next, DateTime now, CancellationToken ct);
    Task<int> AssignConversationAsync(Guid conversationId, Guid userId, string displayName, DateTime now, CancellationToken ct);
    void AddAssignmentLog(Guid conversationId, Guid userId, string displayName, DateTime now);
}

public interface IAutoAssignTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct);
    Task RollbackAsync(CancellationToken ct);
}

public sealed class AutoAssignUseCases(IAutoAssignStore store, Func<string?> currentUserName)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<CrmAutoAssignSettingsResponse> GetSettingsAsync(CancellationToken ct)
        => ToResponse(await store.EnsureSettingsAsync(ct));

    public async Task<CrmAutoAssignSettingsResponse> UpdateSettingsAsync(UpdateCrmAutoAssignSettingsRequest request, CancellationToken ct)
    {
        var ids = (request.AssigneeUserIds ?? []).Where(x => x != Guid.Empty).Distinct().ToList();
        foreach (var id in ids)
            if (!await store.UserExistsAsync(id, ct))
                throw new InvalidOperationException($"Người dùng {id} không tồn tại");
        var settings = await store.EnsureSettingsAsync(ct);
        await store.ReloadSettingsAsync(settings, ct);
        settings.IsEnabled = request.IsEnabled;
        settings.AssigneeUserIdsJson = JsonSerializer.Serialize(ids, JsonOptions);
        settings.NextIndex = ids.Count == 0 ? 0 : settings.NextIndex % ids.Count;
        settings.UpdatedAt = DateTime.UtcNow;
        settings.UpdatedBy = currentUserName();
        await store.SaveChangesAsync(ct);
        return ToResponse(settings);
    }

    public async Task<bool> TryAssignNewConversationAsync(Guid conversationId, CancellationToken ct)
    {
        await store.EnsureSettingsAsync(ct);
        await using var tx = await store.BeginTransactionAsync(ct);
        var activeCache = new Dictionary<Guid, (Guid Id, string DisplayName)?>();
        (Guid Id, string DisplayName) pick = (Guid.Empty, string.Empty);
        var now = DateTime.UtcNow;
        var claimed = false;
        for (var attempt = 0; attempt < 10 && !claimed; attempt++)
        {
            var live = await store.ReadLiveSettingsAsync(ct);
            if (!live.IsEnabled)
            {
                await tx.RollbackAsync(ct);
                return false;
            }
            var activeAssignees = new List<(Guid Id, string DisplayName)>();
            foreach (var id in ParseAssigneeIds(live.AssigneeUserIdsJson))
            {
                if (!activeCache.TryGetValue(id, out var cached))
                {
                    cached = await store.FindActiveUserAsync(id, ct);
                    activeCache[id] = cached;
                }
                if (cached is { } active) activeAssignees.Add(active);
            }
            if (activeAssignees.Count == 0)
            {
                await tx.RollbackAsync(ct);
                return false;
            }
            var start = live.NextIndex < 0 ? 0 : live.NextIndex % activeAssignees.Count;
            pick = activeAssignees[start];
            var next = (start + 1) % activeAssignees.Count;
            claimed = await store.ClaimNextAsync(live.NextIndex, live.AssigneeUserIdsJson, next, now, ct);
        }
        if (!claimed)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        var updated = await store.AssignConversationAsync(conversationId, pick.Id, pick.DisplayName, now, ct);
        if (updated != 1)
        {
            await tx.RollbackAsync(ct);
            return false;
        }
        store.AddAssignmentLog(conversationId, pick.Id, pick.DisplayName, now);
        await store.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static List<Guid> ParseAssigneeIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<Guid>>(json, JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    private static CrmAutoAssignSettingsResponse ToResponse(CrmAutoAssignSettingsModel settings) => new()
    {
        IsEnabled = settings.IsEnabled,
        AssigneeUserIds = ParseAssigneeIds(settings.AssigneeUserIdsJson),
        NextIndex = settings.NextIndex
    };
}
