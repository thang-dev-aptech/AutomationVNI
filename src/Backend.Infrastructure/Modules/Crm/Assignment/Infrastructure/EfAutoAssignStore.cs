using System.Text.Json;
using Backend.Data;
using Backend.Modules.Crm.Assignment.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Backend.Modules.Crm.Assignment.Infrastructure;

public sealed class EfAutoAssignStore(AppDbContext db, UsersService usersService) : IAutoAssignStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public async Task<bool> UserExistsAsync(Guid id, CancellationToken ct)
        => await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct) is not null;

    public async Task<CrmAutoAssignSettingsModel> EnsureSettingsAsync(CancellationToken ct)
    {
        var settings = await db.CrmAutoAssignSettings.FirstOrDefaultAsync(x => x.Id == CrmAutoAssignSettingsModel.SingletonId, ct);
        if (settings is not null) return settings;
        settings = new CrmAutoAssignSettingsModel
        {
            Id = CrmAutoAssignSettingsModel.SingletonId, IsEnabled = false,
            AssigneeUserIdsJson = "[]", NextIndex = 0, CreatedAt = DateTime.UtcNow
        };
        db.CrmAutoAssignSettings.Add(settings);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.Entry(settings).State = EntityState.Detached;
            settings = await db.CrmAutoAssignSettings.SingleAsync(x => x.Id == CrmAutoAssignSettingsModel.SingletonId, ct);
        }
        return settings;
    }

    public Task ReloadSettingsAsync(CrmAutoAssignSettingsModel settings, CancellationToken ct) => db.Entry(settings).ReloadAsync(ct);
    public async Task SaveChangesAsync(CancellationToken ct) => await db.SaveChangesAsync(ct);
    public async Task<IAutoAssignTransaction> BeginTransactionAsync(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is { } current)
        {
            var savepoint = $"auto_assign_{Guid.NewGuid():N}";
            await current.CreateSavepointAsync(savepoint, ct);
            return new SavepointTransaction(current, savepoint);
        }
        return new Transaction(await db.Database.BeginTransactionAsync(ct));
    }

    public async Task<(bool IsEnabled, int NextIndex, string AssigneeUserIdsJson)> ReadLiveSettingsAsync(CancellationToken ct)
    {
        var live = await db.CrmAutoAssignSettings.AsNoTracking()
            .Where(x => x.Id == CrmAutoAssignSettingsModel.SingletonId)
            .Select(x => new { x.IsEnabled, x.NextIndex, x.AssigneeUserIdsJson }).SingleAsync(ct);
        return (live.IsEnabled, live.NextIndex, live.AssigneeUserIdsJson);
    }

    public async Task<(Guid Id, string DisplayName)?> FindActiveUserAsync(Guid id, CancellationToken ct)
    {
        var user = await usersService.FindActiveByIdAsync(id, ct);
        return user is null ? null : (user.Id, UsersService.ResolveDisplayName(user));
    }

    public async Task<bool> ClaimNextAsync(int current, string ids, int next, DateTime now, CancellationToken ct)
        => await db.CrmAutoAssignSettings
            .Where(x => x.Id == CrmAutoAssignSettingsModel.SingletonId && x.IsEnabled && x.NextIndex == current && x.AssigneeUserIdsJson == ids)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextIndex, next).SetProperty(x => x.UpdatedAt, now), ct) == 1;

    public Task<int> AssignConversationAsync(Guid conversationId, Guid userId, string displayName, DateTime now, CancellationToken ct)
        => db.PageConversations
            .Where(x => x.Id == conversationId && !x.IsDeleted && x.AssignedUserId == null && (x.AssignedTo == null || x.AssignedTo == ""))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssignedUserId, userId)
                .SetProperty(x => x.AssignedTo, displayName).SetProperty(x => x.InboxStatus, MessageInboxStatus.InProgress)
                .SetProperty(x => x.UpdatedAt, now), ct);

    public void AddAssignmentLog(Guid conversationId, Guid userId, string displayName, DateTime now)
    {
        db.MessageActionLogs.Add(new MessageActionLogModel
        {
            Id = Guid.NewGuid(), PageConversationId = conversationId, ActionType = MessageActionType.Assign,
            ActorUserId = null, ActorUserName = "system:auto-assign",
            PayloadJson = JsonSerializer.Serialize(new { assignedUserId = userId, assignedTo = displayName, source = "auto-assign" }, JsonOptions),
            Success = true, CreatedAt = now
        });
    }

    private sealed class Transaction(IDbContextTransaction transaction) : IAutoAssignTransaction
    {
        public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
        public Task RollbackAsync(CancellationToken ct) => transaction.RollbackAsync(ct);
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }

    private sealed class SavepointTransaction(IDbContextTransaction transaction, string savepoint) : IAutoAssignTransaction
    {
        public async Task CommitAsync(CancellationToken ct)
            => await transaction.ReleaseSavepointAsync(savepoint, ct);

        public async Task RollbackAsync(CancellationToken ct)
        {
            await transaction.RollbackToSavepointAsync(savepoint, ct);
            await transaction.ReleaseSavepointAsync(savepoint, ct);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
