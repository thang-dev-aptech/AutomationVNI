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
    public const int PageSize = 50, MaxIds = 1000, MaxImportRows = 1000, MaxPeople = 200, MaxMessage = 150, MaxMemberStates = 500, RequestsPerDay = FriendCalls.RequestsPerDay;
    private const int MaxTemplate = 2000, MaxSearch = 100, SelectAllPageSize = 500, MaxMemberName = 300;
    private const string StaffPause = "nhan-vien";

    public async Task<FriendCandidateList> SearchAsync(Guid channelId, string? search, Guid? tagId, int page, CancellationToken ct)
    {
        var (items, total) = await store.SearchCandidatesAsync(SearchText(search), tagId, Math.Clamp(page, 1, 100_000), PageSize, ct);
        return new(await ToDtosAsync(channelId, items, ct), total);
    }

    /// <summary>Đi hết các khách khớp bộ lọc cho tới khi đủ một lượt gửi, nên không bỏ sót người mời được nằm ở cuối.</summary>
    public async Task<FriendCandidateList> SelectAllAsync(Guid channelId, string? search, Guid? tagId, CancellationToken ct)
    {
        var text = SearchText(search);
        var picked = new List<FriendCandidateRow>();
        for (var page = 1; ; page++)
        {
            var (items, total) = await store.SearchCandidatesAsync(text, tagId, page, SelectAllPageSize, ct);
            picked.AddRange(items.Where(CanInvite));
            if (picked.Count >= MaxPeople || items.Count < SelectAllPageSize)
                return new(await ToDtosAsync(channelId, picked.Take(MaxPeople).ToList(), ct), total);
        }
    }

    private static string? SearchText(string? search)
    {
        var text = (search ?? "").Replace("\0", "").Trim();
        if (text.Length > MaxSearch) throw Bad("SEARCH_TOO_LONG", $"Ô tìm tối đa {MaxSearch} ký tự.");
        return text.Length == 0 ? null : text;
    }

    public async Task<FriendCandidateList> ListAsync(Guid channelId, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count > MaxIds) throw Bad("TOO_MANY_IDS", $"Mỗi lần tối đa {MaxIds} khách.");
        var items = await store.ListCandidatesAsync(ids.Distinct().ToList(), ct);
        return new(await ToDtosAsync(channelId, items, ct), items.Count);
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
        var template = CheckRequest(actor, request.StaffId, request.Consent, "Cần xác nhận những người này đã cho số và biết trung tâm sẽ liên hệ.",
            request.ClientRequestId, request.Template);
        var ids = (request.CustomerIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > MaxPeople) throw Bad("RECIPIENT_COUNT", $"Mỗi lượt từ 1 đến {MaxPeople} người.");
        var settings = options.Value;
        if (settings.EffectiveMode == FriendInviteOptions.Off) throw ModeOff();

        if (await FindExistingAsync(actor, request.ClientRequestId, ct) is { } again) return again;

        var people = (await store.ListCandidatesAsync(ids, ct))
            .Where(x => !x.Marked && x.State != FriendCandidateState.NoContact)
            .DistinctBy(x => x.PhoneE164).ToList();
        if (people.Count == 0) return await FindOwnAsync(actor, request.ClientRequestId, ct) ?? throw NoRecipient();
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

        return await SaveAsync(actor, request.ClientRequestId, greetings.Select(x => new FriendInviteItemModel
        {
            CrmCustomerId = x.Person.CustomerId, PhoneE164 = x.Person.PhoneE164, Message = x.Text
        }).ToList(), ct);
    }

    /// <summary>Lượt gửi cho thành viên nhóm mà nhân viên đã tick. Không tạo khách, không tốn lượt tìm số.</summary>
    public async Task<FriendBatchDto> CreateFromMembersAsync(FriendInviteActor actor, CreateFriendMemberBatchRequest request, CancellationToken ct)
    {
        var template = CheckRequest(actor, request.StaffId, request.Consent, "Cần xác nhận bạn đã chọn từng người và nhóm này có liên quan tới trung tâm.",
            request.ClientRequestId, request.Template);
        var group = request.GroupThreadId ?? "";
        if (!FriendCalls.ValidPeerId(group)) throw Bad("GROUP_INVALID", "Mã nhóm không hợp lệ.");
        var asked = request.Members ?? [];
        if (asked.Count is 0 or > MaxPeople) throw Bad("RECIPIENT_COUNT", $"Mỗi lượt từ 1 đến {MaxPeople} người.");
        var own = await store.GetChannelUidAsync(actor.ChannelId, ct);
        var people = asked.Select(x => (Id: x?.UserId ?? "", Name: MemberName(x?.Name))).DistinctBy(x => x.Id).ToList();
        if (people.Any(x => !FriendCalls.ValidPeerId(x.Id) || x.Id == own || x.Name.Length == 0))
            throw Bad("MEMBER_INVALID", "Danh sách có người không hợp lệ, hãy tải lại thành viên nhóm.");
        var settings = options.Value;
        if (settings.EffectiveMode == FriendInviteOptions.Off) throw ModeOff();

        if (await FindExistingAsync(actor, request.ClientRequestId, ct) is { } again) return again;
        if (!settings.AllowsMembers)
            throw new FriendInviteRuleException(409, "TEST_PHONES_ONLY", "Đang ở chế độ thử, chưa mời được thành viên nhóm.");

        var states = await store.GetMemberStatesAsync(actor.ChannelId, people.Select(x => x.Id).ToList(), ct);
        people = people.Where(x => !states.ContainsKey(x.Id)).ToList();
        if (people.Count == 0) return await FindOwnAsync(actor, request.ClientRequestId, ct) ?? throw NoRecipient();

        var channelName = await store.GetChannelNameAsync(actor.ChannelId, ct);
        var greetings = people.Select(x => (Person: x,
            Text: FriendInviteMessage.Expand(template, x.Name, actor.StaffName, channelName).Trim())).ToList();
        var tooLong = greetings.Where(x => x.Text.Length is 0 or > MaxMessage).Select(x => x.Person.Id).ToList();
        if (tooLong.Count > 0)
            throw new FriendInviteRuleException(400, "MESSAGE_LENGTH",
                $"Lời chào sau khi thay tên phải từ 1 đến {MaxMessage} ký tự.", memberIds: tooLong);

        return await SaveAsync(actor, request.ClientRequestId, greetings.Select(x => new FriendInviteItemModel
        {
            PeerId = x.Person.Id, MemberName = x.Person.Name, GroupThreadId = group, Message = x.Text, Status = FriendInviteStatus.Found
        }).ToList(), ct);
    }

    public async Task<FriendMemberStates> MemberStatesAsync(Guid channelId, FriendMemberStateQuery query, CancellationToken ct)
    {
        var ids = (query.UserIds ?? []).Select(x => x ?? "").Distinct().ToList();
        if (ids.Count is 0 or > MaxMemberStates) throw Bad("TOO_MANY_IDS", $"Mỗi lần từ 1 đến {MaxMemberStates} người.");
        if (!ids.All(FriendCalls.ValidPeerId)) throw Bad("MEMBER_INVALID", "Danh sách có người không hợp lệ, hãy tải lại thành viên nhóm.");
        var states = await store.GetMemberStatesAsync(channelId, ids, ct);
        return new(states.Select(x => new FriendMemberStateDto(x.Key, x.Value)).ToList());
    }

    private static string MemberName(string? name)
    {
        var text = (name ?? "").Replace("\0", "").Trim();
        if (text.Length <= MaxMemberName) return text;
        // Không cắt đôi một ký tự ngoài BMP (biểu tượng cảm xúc trong tên).
        return text[..(char.IsHighSurrogate(text[MaxMemberName - 1]) ? MaxMemberName - 1 : MaxMemberName)];
    }

    private static string CheckRequest(FriendInviteActor actor, Guid? staffId, bool consent, string consentMessage, Guid clientRequestId, string? template)
    {
        if (staffId != actor.UserId)
            throw new FriendInviteRuleException(409, "STAFF_CHANGED", "Nhân viên khác vừa đăng nhập CRM, hãy chọn và xác nhận lại.");
        if (!consent) throw Bad("CONSENT_REQUIRED", consentMessage);
        if (clientRequestId == Guid.Empty) throw Bad("REQUEST_ID_REQUIRED", "Thiếu mã yêu cầu.");
        var text = (template ?? "").Replace("\0", "").Trim();
        return text.Length is 0 or > MaxTemplate ? throw Bad("MESSAGE_REQUIRED", "Lời chào trống hoặc quá dài.") : text;
    }

    // Chính yêu cầu trùng có thể vừa tạo lượt xong, nên mọi người trong đó đã "đang trong lượt": nơi gọi phải tìm lại lượt đó trước khi báo lỗi này.
    private static FriendInviteRuleException NoRecipient() => Bad("NO_RECIPIENT", "Không còn ai trong danh sách có thể mời.");

    /// <summary>Lượt đã tạo bởi chính yêu cầu này. Kênh đang có lượt khác chưa xong thì báo lỗi.</summary>
    private async Task<FriendBatchDto?> FindExistingAsync(FriendInviteActor actor, Guid clientRequestId, CancellationToken ct)
    {
        if (await FindOwnAsync(actor, clientRequestId, ct) is { } again) return again;
        if (!await store.HasOpenBatchAsync(actor.ChannelId, ct)) return null;
        // Yêu cầu trùng có thể vừa ghi xong giữa hai câu hỏi trên.
        return await FindOwnAsync(actor, clientRequestId, ct) ?? throw BatchOpen();
    }

    private async Task<FriendBatchDto> SaveAsync(FriendInviteActor actor, Guid clientRequestId, List<FriendInviteItemModel> items, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var batch = new FriendInviteBatchModel
        {
            Id = Guid.NewGuid(), SocialChannelId = actor.ChannelId, CreatedByUserId = actor.UserId,
            CreatedByName = actor.StaffName, CreatedBy = actor.StaffName, CreatedAt = now,
            ClientRequestId = clientRequestId, Status = FriendBatchStatus.Running, ConsentConfirmedAt = now
        };
        foreach (var (item, index) in items.Select((x, i) => (x, i)))
        {
            item.Id = Guid.NewGuid();
            item.BatchId = batch.Id;
            item.SocialChannelId = actor.ChannelId;
            item.Position = index;
            item.CreatedAt = now;
            item.CreatedBy = actor.StaffName;
        }
        if (!await store.TryAddBatchAsync(actor.DeviceId, batch, items, ct))
            return await FindOwnAsync(actor, clientRequestId, ct) ?? throw BatchOpen();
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

    private static bool CanInvite(FriendCandidateRow row)
        => !row.Marked && row.State is not (FriendCandidateState.NoContact or FriendCandidateState.InBatch or FriendInviteStatus.Friend);

    private async Task<List<FriendCandidateDto>> ToDtosAsync(Guid channelId, List<FriendCandidateRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var zalo = await store.ZaloIdsAsync(channelId, rows.Select(x => x.CustomerId).ToList(), ct);
        return rows.Select(row => new FriendCandidateDto(row.CustomerId, row.Name, row.PhoneE164, row.State, row.StateAt, CanInvite(row),
            zalo[row.CustomerId].ToList())).ToList();
    }

    private static FriendInviteRuleException Bad(string code, string message) => new(400, code, message);
    private static FriendInviteRuleException ModeOff() => new(409, "FRIEND_INVITE_OFF", "Gửi lời mời kết bạn chưa được bật.");
    private static FriendInviteRuleException BatchOpen() => new(409, "BATCH_OPEN", "Tài khoản Zalo này đang có một lượt gửi chưa xong.");
}
