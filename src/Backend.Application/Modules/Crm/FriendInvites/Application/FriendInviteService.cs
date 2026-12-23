using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.Extensions.Options;

namespace Backend.Modules.Crm.FriendInvites.Application;

/// <summary>Danh sách khách, nhập danh sách và lượt gửi lời mời kết bạn cho màn Kết bạn của tiện ích Zalo.</summary>
public sealed class FriendInviteService(
    IFriendInviteStore store,
    CrmCustomerCareService care,
    IOptionsSnapshot<FriendInviteOptions> options,
    TimeProvider clock)
{
    public const int PageSize = 50, MaxIds = 1000, MaxImportRows = 1000, MaxPeople = 200, MaxMessage = 150, RequestsPerDay = FriendCalls.RequestsPerDay;
    private const int MaxTemplate = 2000, MaxSearch = 100, SelectAllPageSize = 500;
    private const string StaffPause = "nhan-vien";

    public async Task<FriendCandidateList> SearchAsync(string? search, Guid? tagId, int page, CancellationToken ct)
    {
        var (items, total) = await store.SearchCandidatesAsync(SearchText(search), tagId, Math.Clamp(page, 1, 100_000), PageSize, ct);
        return new(items.Select(ToDto).ToList(), total);
    }

    /// <summary>Đi hết các khách khớp bộ lọc cho tới khi đủ một lượt gửi, nên không bỏ sót người mời được nằm ở cuối.</summary>
    public async Task<FriendCandidateList> SelectAllAsync(string? search, Guid? tagId, CancellationToken ct)
    {
        var text = SearchText(search);
        var picked = new List<FriendCandidateDto>();
        for (var page = 1; ; page++)
        {
            var (items, total) = await store.SearchCandidatesAsync(text, tagId, page, SelectAllPageSize, ct);
            picked.AddRange(items.Select(ToDto).Where(x => x.CanInvite));
            if (picked.Count >= MaxPeople || items.Count < SelectAllPageSize) return new(picked.Take(MaxPeople).ToList(), total);
        }
    }

    private static string? SearchText(string? search)
    {
        var text = (search ?? "").Replace("\0", "").Trim();
        if (text.Length > MaxSearch) throw Bad("SEARCH_TOO_LONG", $"Ô tìm tối đa {MaxSearch} ký tự.");
        return text.Length == 0 ? null : text;
    }

    public async Task<FriendCandidateList> ListAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count > MaxIds) throw Bad("TOO_MANY_IDS", $"Mỗi lần tối đa {MaxIds} khách.");
        var items = await store.ListCandidatesAsync(ids.Distinct().ToList(), ct);
        return new(items.Select(ToDto).ToList(), items.Count);
    }

    public async Task<FriendImportPreview> PreviewImportAsync(FriendImportRequest request, CancellationToken ct)
    {
        var rows = await care.PreviewRowsAsync(ImportRows(request), ct);
        var view = rows.Select(row => row.Status == "duplicate_phone"
            ? new FriendImportPreviewRow(row.LineNumber, "existing", "Đã có trong CRM, giữ nguyên tên và ghi chú")
            : new FriendImportPreviewRow(row.LineNumber, row.Status, row.Message)).ToList();
        return new(view, view.Count(x => x.Status == "create"), view.Count(x => x.Status == "existing"),
            view.Count(x => x.Status == "invalid"));
    }

    public Task<CrmRowImportResult> CommitImportAsync(FriendImportRequest request, CancellationToken ct)
        => care.CommitRowsAsync(ImportRows(request), "ZaloFriendImport", ct);

    public async Task<FriendBatchDto> CreateAsync(FriendInviteActor actor, CreateFriendBatchRequest request, CancellationToken ct)
    {
        if (request.StaffId != actor.UserId)
            throw new FriendInviteRuleException(409, "STAFF_CHANGED", "Nhân viên khác vừa đăng nhập CRM, hãy chọn và xác nhận lại.");
        if (!request.Consent) throw Bad("CONSENT_REQUIRED", "Cần xác nhận những người này đã cho số và biết trung tâm sẽ liên hệ.");
        if (request.ClientRequestId == Guid.Empty) throw Bad("REQUEST_ID_REQUIRED", "Thiếu mã yêu cầu.");
        var template = (request.Template ?? "").Replace("\0", "").Trim();
        if (template.Length is 0 or > MaxTemplate) throw Bad("MESSAGE_REQUIRED", "Lời chào trống hoặc quá dài.");
        var ids = (request.CustomerIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > MaxPeople) throw Bad("RECIPIENT_COUNT", $"Mỗi lượt từ 1 đến {MaxPeople} người.");
        var settings = options.Value;
        if (settings.EffectiveMode == FriendInviteOptions.Off) throw ModeOff();

        if (await FindOwnAsync(actor, request.ClientRequestId, ct) is { } again) return again;
        if (await store.HasOpenBatchAsync(actor.ChannelId, ct))
            // Yêu cầu trùng có thể vừa ghi xong giữa hai câu hỏi trên.
            return await FindOwnAsync(actor, request.ClientRequestId, ct) ?? throw BatchOpen();

        var people = (await store.ListCandidatesAsync(ids, ct))
            .Where(x => !x.Marked && x.State != FriendCandidateState.NoContact)
            .DistinctBy(x => x.PhoneE164).ToList();
        if (people.Count == 0) throw Bad("NO_RECIPIENT", "Không còn ai trong danh sách có thể mời.");
        var blocked = people.Where(x => !settings.Allows(x.PhoneE164)).Select(x => x.CustomerId).ToList();
        if (blocked.Count > 0)
            throw new FriendInviteRuleException(409, "TEST_PHONES_ONLY", "Đang ở chế độ thử, chỉ mời được các số thử.", blocked);

        var channelName = await store.GetChannelNameAsync(actor.ChannelId, ct);
        var greetings = people.Select(x => (Person: x,
            Text: FriendInviteMessage.Expand(template, x.Name, actor.StaffName, channelName).Trim())).ToList();
        var tooLong = greetings.Where(x => x.Text.Length is 0 or > MaxMessage).Select(x => x.Person.CustomerId).ToList();
        if (tooLong.Count > 0)
            throw new FriendInviteRuleException(400, "MESSAGE_LENGTH",
                $"Lời chào sau khi thay tên phải từ 1 đến {MaxMessage} ký tự.", tooLong);

        var now = clock.GetUtcNow().UtcDateTime;
        var batch = new FriendInviteBatchModel
        {
            Id = Guid.NewGuid(), SocialChannelId = actor.ChannelId, CreatedByUserId = actor.UserId,
            CreatedByName = actor.StaffName, CreatedBy = actor.StaffName, CreatedAt = now,
            ClientRequestId = request.ClientRequestId, Status = FriendBatchStatus.Running, ConsentConfirmedAt = now
        };
        var items = greetings.Select((x, index) => new FriendInviteItemModel
        {
            Id = Guid.NewGuid(), BatchId = batch.Id, SocialChannelId = actor.ChannelId, CrmCustomerId = x.Person.CustomerId,
            PhoneE164 = x.Person.PhoneE164, Message = x.Text, Position = index, CreatedAt = now, CreatedBy = actor.StaffName
        }).ToList();
        if (!await store.TryAddBatchAsync(actor.DeviceId, batch, items, ct))
            return await FindOwnAsync(actor, request.ClientRequestId, ct) ?? throw BatchOpen();
        return (await store.GetBatchAsync(actor.ChannelId, batch.Id, ct))!;
    }

    public async Task<FriendInviteCurrent> CurrentAsync(FriendInviteActor actor, bool canImport, CancellationToken ct)
    {
        var used = await store.CountRequestsSinceAsync(actor.ChannelId, VietnamDayStartUtc(), ct);
        return new(options.Value.EffectiveMode, Math.Max(0, RequestsPerDay - used), await store.GetLatestBatchAsync(actor.ChannelId, ct),
            canImport, actor.UserId, actor.StaffName, await store.GetChannelNameAsync(actor.ChannelId, ct));
    }

    public Task<FriendBatchDto> PauseAsync(Guid channelId, Guid batchId, CancellationToken ct)
        => ChangeAsync(channelId, batchId, FriendBatchStatus.Paused, now => store.TrySetStatusAsync(
            channelId, batchId, FriendBatchStatus.Running, FriendBatchStatus.Paused, StaffPause, now, ct), ct);

    public Task<FriendBatchDto> ResumeAsync(Guid channelId, Guid batchId, CancellationToken ct)
    {
        if (options.Value.EffectiveMode == FriendInviteOptions.Off) throw ModeOff();
        return ChangeAsync(channelId, batchId, FriendBatchStatus.Running, now => store.TrySetStatusAsync(
            channelId, batchId, FriendBatchStatus.Paused, FriendBatchStatus.Running, null, now, ct), ct);
    }

    public Task<FriendBatchDto> CancelAsync(Guid channelId, Guid batchId, CancellationToken ct)
        => ChangeAsync(channelId, batchId, FriendBatchStatus.Cancelled, now => store.TryCancelAsync(channelId, batchId, now, ct), ct);

    // Bấm lại nút khi lượt đã ở đúng trạng thái đó thì coi là xong.
    private async Task<FriendBatchDto> ChangeAsync(Guid channelId, Guid batchId, string target, Func<DateTime, Task<bool>> change, CancellationToken ct)
    {
        var changed = await change(clock.GetUtcNow().UtcDateTime);
        var batch = await store.GetBatchAsync(channelId, batchId, ct)
            ?? throw new FriendInviteRuleException(404, "NOT_FOUND", "Lượt gửi không tồn tại.");
        if (!changed && batch.Status != target)
            throw new FriendInviteRuleException(409, "BATCH_STATE", "Lượt gửi đã đổi trạng thái, hãy tải lại.");
        return batch;
    }

    private async Task<FriendBatchDto?> FindOwnAsync(FriendInviteActor actor, Guid clientRequestId, CancellationToken ct)
    {
        if (await store.FindByRequestAsync(clientRequestId, ct) is not { } batch) return null;
        if (batch.SocialChannelId != actor.ChannelId || batch.CreatedByUserId != actor.UserId)
            throw new FriendInviteRuleException(409, "REQUEST_ID_USED", "Mã yêu cầu đã được dùng.");
        return await store.GetBatchAsync(actor.ChannelId, batch.Id, ct);
    }

    private DateTime VietnamDayStartUtc()
    {
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), CrmVietnamTime.Zone);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified), CrmVietnamTime.Zone);
    }

    private static List<CrmImportRow> ImportRows(FriendImportRequest request)
    {
        var rows = request.Rows ?? [];
        if (rows.Count is 0 or > MaxImportRows || rows.Contains(null))
            throw Bad("IMPORT_ROWS", $"Cần từ 1 đến {MaxImportRows} dòng.");
        return rows.Select(x => x!).ToList();
    }

    private static FriendCandidateDto ToDto(FriendCandidateRow row) => new(row.CustomerId, row.Name, row.PhoneE164, row.State, row.StateAt,
        !row.Marked && row.State is not (FriendCandidateState.NoContact or FriendCandidateState.InBatch or FriendInviteStatus.Friend));
    private static FriendInviteRuleException Bad(string code, string message) => new(400, code, message);
    private static FriendInviteRuleException ModeOff() => new(409, "FRIEND_INVITE_OFF", "Gửi lời mời kết bạn chưa được bật.");
    private static FriendInviteRuleException BatchOpen() => new(409, "BATCH_OPEN", "Tài khoản Zalo này đang có một lượt gửi chưa xong.");
}
