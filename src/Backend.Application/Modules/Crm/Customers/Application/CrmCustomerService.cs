using System.Text.Json;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.SocialChannel.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Customers.Application;

public class CrmCustomerService(
    ICrmCustomerQueries queries,
    ICrmCustomerStore store,
    ICrmCustomerMergeStore mergeStore,
    IUserContext userContext,
    ICustomerIdentityStore identityStore)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Tự tạo/gắn khách theo khớp chính xác (Platform, SocialChannelId, ExternalId).
    /// KHÔNG gộp khác Page / khác ExternalId / chỉ trùng tên hoặc số.
    /// </summary>
    public async Task<Guid> EnsureLinkedAsync(
        SocialPlatform platform,
        Guid socialChannelId,
        string externalId,
        string? displayName,
        CrmIdentitySource source,
        string? avatarUrl = null,
        CancellationToken ct = default)
    {
        var useCase = new CustomerIdentityLinking(identityStore);
        return await useCase.EnsureLinkedAsync(platform, socialChannelId, externalId, displayName, source, avatarUrl, ct);
    }

    public async Task SuggestPhonesFromTextAsync(
        Guid customerId,
        string? text,
        Guid? sourceMessageId = null,
        Guid? sourceCommentId = null,
        CancellationToken ct = default)
    {
        var useCase = new CustomerIdentityLinking(identityStore);
        await useCase.SuggestPhonesFromTextAsync(customerId, text, sourceMessageId, sourceCommentId, ct);
    }

    public async Task SuggestPhonesFromMessageAsync(Guid customerId, string? text, Guid messageId, CancellationToken ct = default)
    {
        var useCase = new CustomerIdentityLinking(identityStore);
        await useCase.SuggestPhonesFromMessageAsync(customerId, text, messageId, ct);
    }

    public async Task SuggestMissingPhonesFromTextAsync(
        Guid customerId,
        string? text,
        Guid? sourceMessageId = null,
        Guid? sourceCommentId = null,
        CancellationToken ct = default)
    {
        var useCase = new CustomerIdentityLinking(identityStore);
        await useCase.SuggestMissingPhonesFromTextAsync(customerId, text, sourceMessageId, sourceCommentId, ct);
    }

    /// <summary>Kênh có thể vừa bị xoá sau khi danh sách được đọc: bỏ qua dòng đó, không dừng cả lượt.</summary>
    private async Task TryLinkAsync(SocialPlatform platform, Guid socialChannelId, string externalId, string? displayName,
        CrmIdentitySource source, string? avatarUrl, CancellationToken ct)
    {
        try { await EnsureLinkedAsync(platform, socialChannelId, externalId, displayName, source, avatarUrl, ct); }
        catch (KeyNotFoundException) { }
    }

    public async Task<CrmCustomerBackfillResult> BackfillAsync(CancellationToken ct = default)
    {
        var result = new CrmCustomerBackfillResult();
        var (beforeCustomers, beforeIdentities) = await queries.CountActiveAsync(ct);

        var conversations = await queries.ListBackfillConversationsAsync(ct);
        result.ConversationsScanned = conversations.Count;

        foreach (var c in conversations)
        {
            await TryLinkAsync(
                c.Platform,
                c.SocialChannelId,
                c.ParticipantExternalId,
                c.ParticipantName,
                CrmIdentitySource.Message,
                c.ParticipantAvatarUrl,
                ct);
        }

        var comments = await queries.ListBackfillCommentsAsync(ct);
        result.CommentsScanned = comments.Count;

        foreach (var c in comments)
        {
            await TryLinkAsync(
                c.Platform,
                c.SocialChannelId,
                c.AuthorExternalId,
                c.AuthorName,
                CrmIdentitySource.Comment,
                avatarUrl: null,
                ct);
        }

        var (afterCustomers, afterIdentities) = await queries.CountActiveAsync(ct);
        result.CustomersCreated = Math.Max(0, afterCustomers - beforeCustomers);
        result.IdentitiesLinked = Math.Max(0, afterIdentities - beforeIdentities);
        result.AlreadyLinked = Math.Max(0, afterIdentities - result.IdentitiesLinked);

        await AddLogAsync(null, "Backfill", JsonSerializer.Serialize(result, JsonOpts), ct);
        return result;
    }

    public Task<PagedResult<CrmCustomerListItemResponse>> FilterAsync(
        CrmCustomerFilterRequest request, CancellationToken ct = default)
        => queries.FilterAsync(request, ct);

    public Task<CrmCustomerDetailResponse?> GetAsync(Guid id, CancellationToken ct = default)
        => queries.GetAsync(id, ct);

    public async Task<IReadOnlyList<CrmMergeSuggestionResponse>> ListMergeSuggestionsAsync(
        CancellationToken ct = default)
    {
        var customers = await queries.ListMergeCandidatesAsync(ct);

        var suggestions = new List<CrmMergeSuggestionResponse>();
        var seenPairs = new HashSet<string>(StringComparer.Ordinal);

        void AddPair(Guid a, string aName, Guid b, string bName, string reason, string? phone, string? name)
        {
            if (a == b) return;
            var key = a.CompareTo(b) < 0 ? $"{a}:{b}:{reason}" : $"{b}:{a}:{reason}";
            if (!seenPairs.Add(key)) return;
            var (leftId, leftName, rightId, rightName) = a.CompareTo(b) < 0
                ? (a, aName, b, bName)
                : (b, bName, a, aName);
            suggestions.Add(new CrmMergeSuggestionResponse
            {
                CustomerAId = leftId,
                CustomerAName = leftName,
                CustomerBId = rightId,
                CustomerBName = rightName,
                Reason = reason,
                SharedPhoneE164 = phone,
                SharedDisplayName = name
            });
        }

        var byPhone = customers
            .Where(x => !string.IsNullOrWhiteSpace(x.PhoneE164))
            .GroupBy(x => x.PhoneE164!, StringComparer.Ordinal);
        foreach (var g in byPhone)
        {
            var list = g.ToList();
            for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
                AddPair(list[i].Id, list[i].DisplayName, list[j].Id, list[j].DisplayName,
                    "same-phone", g.Key, null);
        }

        var byName = customers
            .Where(x => !string.IsNullOrWhiteSpace(x.DisplayName))
            .GroupBy(x => NormalizeName(x.DisplayName));
        foreach (var g in byName)
        {
            if (string.IsNullOrEmpty(g.Key)) continue;
            var list = g.ToList();
            if (list.Count < 2) continue;
            for (var i = 0; i < list.Count; i++)
            for (var j = i + 1; j < list.Count; j++)
                AddPair(list[i].Id, list[i].DisplayName, list[j].Id, list[j].DisplayName,
                    "same-name", null, list[i].DisplayName);
        }

        // Cùng ExternalId ở Page khác → gợi ý (không tự gộp). Đối chiếu các ứng viên trong bộ nhớ.
        var identities = await queries.ListMergeIdentitiesAsync(ct);

        var nameById = customers.GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().DisplayName);
        foreach (var g in identities.GroupBy(x => new { x.Platform, x.ExternalId }))
        {
            if (g.Select(x => x.SocialChannelId).Distinct().Count() <= 1) continue;
            var ids = g.Select(x => x.CrmCustomerId).Where(nameById.ContainsKey).Distinct().ToList();
            for (var i = 0; i < ids.Count; i++)
            for (var j = i + 1; j < ids.Count; j++)
                AddPair(ids[i], nameById[ids[i]], ids[j], nameById[ids[j]],
                    "same-external-id-different-page", null, null);
        }

        return suggestions;
    }

    public async Task<CrmCustomerMergeResult> MergeAsync(
        Guid keptCustomerId, Guid sourceCustomerId, CancellationToken ct = default)
    {
        if (keptCustomerId == sourceCustomerId)
            throw new InvalidOperationException("Không thể gộp khách với chính mình");

        // Đọc và xác định chủ sở hữu ngay trong transaction; mọi lệnh chuyển đều kèm điều kiện chủ cũ.
        await using var tx = await mergeStore.BeginTransactionAsync(ct);

        var firstId = keptCustomerId.CompareTo(sourceCustomerId) < 0 ? keptCustomerId : sourceCustomerId;
        var secondId = firstId == keptCustomerId ? sourceCustomerId : keptCustomerId;
        var first = await store.FindActiveCustomerForUpdateAsync(firstId, ct);
        var second = await store.FindActiveCustomerForUpdateAsync(secondId, ct);
        var kept = (keptCustomerId == firstId ? first : second)
                   ?? throw new KeyNotFoundException("Khách giữ lại không tồn tại");
        var source = (sourceCustomerId == firstId ? first : second)
                     ?? throw new KeyNotFoundException("Khách nguồn không tồn tại");

        var links = await mergeStore.LoadSourceLinksAsync(sourceCustomerId, ct);

        var snapshot = new MergeSnapshot
        {
            SourceCustomerId = source.Id,
            SourceDisplayName = source.DisplayName,
            SourcePhoneE164 = source.PhoneE164,
            SourceCreatedAt = source.CreatedAt,
            SourceCreatedBy = source.CreatedBy,
            KeptPhoneBefore = kept.PhoneE164,
            IdentityIds = links.IdentityIds,
            NoteIds = links.NoteIds,
            ReminderIds = links.ReminderIds,
            TagLinkIds = links.TagLinkIds,
            PhoneSuggestionIds = links.PhoneSuggestionIds,
            OpportunityIds = links.OpportunityIds
        };

        var staffDeletedPhones = await mergeStore.LoadStaffDeletedPhonesAsync(sourceCustomerId, ct);
        foreach (var deleted in staffDeletedPhones)
        {
            if (kept.PhoneE164 == deleted.PhoneE164
                || await mergeStore.HasOpenPhoneAsync(keptCustomerId, deleted.PhoneE164, ct)) continue;
            var now = DateTime.UtcNow;
            var copy = new CrmCustomerPhoneSuggestionModel
            {
                Id = Guid.NewGuid(), CrmCustomerId = keptCustomerId, PhoneE164 = deleted.PhoneE164,
                RawMatched = deleted.RawMatched, IsDeleted = true, IsDismissed = true, DeletedByStaff = true,
                CreatedAt = now, CreatedBy = userContext.GetCurrentUserName(), DeletedAt = now,
                DeletedBy = userContext.GetCurrentUserName()
            };
            mergeStore.StageStaffDeletionCopy(copy);
            snapshot.StaffDeletionCopyIds.Add(copy.Id);
        }

        await mergeStore.MoveSourceLinksAsync(sourceCustomerId, keptCustomerId, links, ct);

        // Tag: bỏ link trùng tag đã có trên kept
        var (keptTagIds, sourceTags) = await mergeStore.LoadTagsForMergeAsync(keptCustomerId, links.TagLinkIds, ct);
        foreach (var link in sourceTags)
        {
            if (keptTagIds.Contains(link.CrmTagId))
            {
                link.IsDeleted = true;
                link.DeletedAt = DateTime.UtcNow;
                link.DeletedBy = userContext.GetCurrentUserName();
            }
            else
            {
                link.CrmCustomerId = keptCustomerId;
                link.UpdatedAt = DateTime.UtcNow;
            }
        }

        var (sourceSuggestions, keptSuggestionPhones) =
            await mergeStore.LoadPhoneSuggestionsForMergeAsync(keptCustomerId, links.PhoneSuggestionIds, ct);
        foreach (var s in sourceSuggestions)
        {
            if (keptSuggestionPhones.Contains(s.PhoneE164) || kept.PhoneE164 == s.PhoneE164)
            {
                s.IsDeleted = true;
                s.DeletedAt = DateTime.UtcNow;
            }
            else
            {
                s.CrmCustomerId = keptCustomerId;
                s.UpdatedAt = DateTime.UtcNow;
            }
        }

        if (string.IsNullOrWhiteSpace(kept.PhoneE164) && !string.IsNullOrWhiteSpace(source.PhoneE164))
            kept.PhoneE164 = source.PhoneE164;

        source.IsDeleted = true;
        source.DeletedAt = DateTime.UtcNow;
        source.DeletedBy = userContext.GetCurrentUserName();
        source.UpdatedAt = DateTime.UtcNow;
        kept.UpdatedAt = DateTime.UtcNow;
        kept.UpdatedBy = userContext.GetCurrentUserName();

        var mergeRecord = new CrmCustomerMergeRecordModel
        {
            Id = Guid.NewGuid(),
            KeptCustomerId = keptCustomerId,
            MergedCustomerId = sourceCustomerId,
            SnapshotJson = JsonSerializer.Serialize(snapshot, JsonOpts),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        mergeStore.StageMergeRecord(mergeRecord);

        await store.SaveChangesAsync(ct);
        // Nhật ký hành động chỉ giữ id và số lượng; snapshot cá nhân nằm riêng ở bản ghi gộp để tách.
        await AddLogAsync(keptCustomerId, "Merge", MergeLogPayload(mergeRecord.Id, snapshot), ct);
        await tx.CommitAsync(ct);

        return new CrmCustomerMergeResult
        {
            MergeRecordId = mergeRecord.Id,
            KeptCustomerId = keptCustomerId,
            MergedCustomerId = sourceCustomerId
        };
    }

    public async Task SplitAsync(Guid mergeRecordId, CancellationToken ct = default)
    {
        await using var tx = await mergeStore.BeginTransactionAsync(ct);
        var record = await mergeStore.FindMergeRecordAsync(mergeRecordId, ct)
            ?? throw new KeyNotFoundException("Bản ghi gộp không tồn tại");
        if (record.IsUndone)
            throw new InvalidOperationException("Gộp này đã được tách lại");

        var snapshot = JsonSerializer.Deserialize<MergeSnapshot>(record.SnapshotJson, JsonOpts)
                       ?? throw new InvalidOperationException("Snapshot gộp không hợp lệ");

        var keptId = record.KeptCustomerId;
        var sourceId = snapshot.SourceCustomerId;
        var firstId = keptId.CompareTo(sourceId) < 0 ? keptId : sourceId;
        var secondId = firstId == keptId ? sourceId : keptId;
        await mergeStore.FindCustomerForUpdateIncludingDeletedAsync(firstId, ct);
        await mergeStore.FindCustomerForUpdateIncludingDeletedAsync(secondId, ct);
        await mergeStore.ReloadMergeRecordAsync(record, ct);
        if (record.IsUndone)
            throw new InvalidOperationException("Gộp này đã được tách lại");

        // Chỉ hoàn tác những gì vẫn thuộc khách giữ lại (hoặc còn ở khách nguồn). Dữ liệu đã sang khách thứ ba
        // (gộp chồng) thì tách sẽ làm lệch cây liên kết: từ chối toàn bộ, không ghi một phần.
        // Khách giữ lại đã bị gộp tiếp vào khách khác (lần gộp đó chưa tách) thì cũng là gộp chồng, kể cả khi
        // snapshot không có ID liên kết nào để phát hiện (khách nguồn chỉ có SĐT).
        var links = new CustomerMergeLinks(
            snapshot.IdentityIds, snapshot.NoteIds, snapshot.ReminderIds,
            snapshot.TagLinkIds, snapshot.PhoneSuggestionIds, snapshot.OpportunityIds);
        var movedElsewhere = await mergeStore.HasLinksMovedElsewhereAsync(record.Id, keptId, sourceId, links, ct);
        if (movedElsewhere)
            throw new InvalidOperationException(
                "Không thể tách: dữ liệu của lần gộp này đã được gộp tiếp sang khách khác. Hãy tách lần gộp sau trước.");

        var source = await mergeStore.FindSourceForRestoreAsync(sourceId, ct);
        if (source is null)
        {
            source = new CrmCustomerModel
            {
                Id = snapshot.SourceCustomerId,
                DisplayName = snapshot.SourceDisplayName,
                PhoneE164 = snapshot.SourcePhoneE164,
                CreatedAt = snapshot.SourceCreatedAt,
                CreatedBy = snapshot.SourceCreatedBy
            };
            mergeStore.StageRestoredCustomer(source);
        }
        else
        {
            source.IsDeleted = false;
            source.DeletedAt = null;
            source.DeletedBy = null;
            source.DisplayName = snapshot.SourceDisplayName;
            source.PhoneE164 = snapshot.SourcePhoneE164;
            source.UpdatedAt = DateTime.UtcNow;
        }

        var kept = await store.FindActiveCustomerAsync(keptId, ct);
        if (kept is not null)
            kept.PhoneE164 = snapshot.KeptPhoneBefore;

        await mergeStore.RestoreMergeLinksAsync(sourceId, links, ct);
        await mergeStore.ClearStaffDeletionCopiesAsync(snapshot.StaffDeletionCopyIds, ct);

        record.IsUndone = true;
        record.UpdatedAt = DateTime.UtcNow;
        record.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveChangesAsync(ct);
        await AddLogAsync(record.KeptCustomerId, "Split", MergeLogPayload(record.Id, snapshot), ct);
        await tx.CommitAsync(ct);
    }

    public async Task ConfirmPhoneAsync(Guid customerId, ConfirmPhoneRequest request, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        var customer = await store.FindActiveCustomerForUpdateAsync(customerId, ct)
                       ?? throw new KeyNotFoundException("Khách không tồn tại");

        string e164;
        Guid? sourceSuggestionId = null;
        if (request.SuggestionId.HasValue)
        {
            var suggestion = await store.FindOpenPhoneSuggestionAsync(customerId, request.SuggestionId.Value, ct)
                ?? throw new KeyNotFoundException("Số điện thoại khác không tồn tại");
            e164 = suggestion.PhoneE164;
            suggestion.IsDismissed = true;
            suggestion.UpdatedAt = DateTime.UtcNow;
            suggestion.UpdatedBy = userContext.GetCurrentUserName();
            sourceSuggestionId = suggestion.Id;
        }
        else
        {
            e164 = VietnamesePhoneNormalizer.TryNormalize(request.PhoneE164)
                   ?? throw new InvalidOperationException("Số điện thoại không hợp lệ (cần di động VN)");
        }

        var previousPrimary = customer.PhoneE164;
        customer.PhoneE164 = e164;
        customer.UpdatedAt = DateTime.UtcNow;
        customer.UpdatedBy = userContext.GetCurrentUserName();

        // A promoted other phone is represented by IsDismissed; the prior primary becomes an active other.
        var dupes = await store.ListPhoneSuggestionsForNumberAsync(customerId, e164, ct);
        foreach (var d in dupes)
        {
            d.IsDismissed = true;
            d.UpdatedAt = DateTime.UtcNow;
            d.UpdatedBy = userContext.GetCurrentUserName();
        }

        if (!string.IsNullOrWhiteSpace(previousPrimary) && previousPrimary != e164)
            await EnsureOtherPhoneAsync(customerId, previousPrimary, ct);

        StageLog(customerId, "SetPrimaryPhone", System.Text.Json.JsonSerializer.Serialize(new { sourceSuggestionId }));
        await store.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteOtherPhoneAsync(Guid customerId, Guid phoneId, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        _ = await store.FindActiveCustomerForUpdateAsync(customerId, ct)
            ?? throw new KeyNotFoundException("Khách không tồn tại");
        var phone = await store.FindOpenPhoneSuggestionAsync(customerId, phoneId, ct)
            ?? throw new KeyNotFoundException("Số điện thoại khác không tồn tại");
        phone.IsDeleted = true;
        phone.IsDismissed = true;
        phone.DeletedByStaff = true;
        phone.DeletedAt = DateTime.UtcNow;
        phone.DeletedBy = userContext.GetCurrentUserName();
        phone.UpdatedAt = phone.DeletedAt;
        phone.UpdatedBy = phone.DeletedBy;
        StageLog(customerId, "DeleteOtherPhone", System.Text.Json.JsonSerializer.Serialize(new { phoneId }));
        await store.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task EnsureOtherPhoneAsync(Guid customerId, string phone, CancellationToken ct)
    {
        var matches = await store.ListPhoneSuggestionsForNumberAsync(customerId, phone, ct);
        var active = matches.FirstOrDefault(x => !x.IsDeleted);
        if (active is not null)
        {
            active.IsDismissed = false;
            active.UpdatedAt = DateTime.UtcNow;
            active.UpdatedBy = userContext.GetCurrentUserName();
            return;
        }

        store.StagePhoneSuggestion(new CrmCustomerPhoneSuggestionModel
        {
            Id = Guid.NewGuid(), CrmCustomerId = customerId, PhoneE164 = phone,
            CreatedAt = DateTime.UtcNow, CreatedBy = userContext.GetCurrentUserName()
        });
    }

    public async Task AttachTagAsync(Guid customerId, Guid tagId, CancellationToken ct = default)
    {
        if (!await store.CustomerExistsAsync(customerId, ct))
            throw new KeyNotFoundException("Khách không tồn tại");
        if (!await store.TagExistsAsync(tagId, ct))
            throw new KeyNotFoundException("Tag không tồn tại");

        var exists = await store.HasTagAsync(customerId, tagId, ct);
        if (exists) return;

        store.StageTagLink(new CrmCustomerTagLinkModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerId,
            CrmTagId = tagId,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        });
        await store.SaveChangesAsync(ct);
    }

    public async Task DetachTagAsync(Guid customerId, Guid tagId, CancellationToken ct = default)
    {
        var link = await store.FindActiveTagLinkAsync(customerId, tagId, ct);
        if (link is null) return;
        link.IsDeleted = true;
        link.DeletedAt = DateTime.UtcNow;
        link.DeletedBy = userContext.GetCurrentUserName();
        StageLog(customerId, "DetachTag", tagId.ToString());
        await store.SaveChangesAsync(ct);
    }

    public async Task AddLogAsync(Guid? customerId, string action, string? payload, CancellationToken ct = default)
    {
        StageLog(customerId, action, payload);
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Thêm dòng audit vào change tracker, không lưu: SaveChanges kế tiếp ghi nó cùng thay đổi chính.</summary>
    public void StageLog(Guid? customerId, string action, string? payload)
    {
        store.StageActionLog(new CrmCustomerActionLogModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerId,
            ActionType = action,
            ActorUserId = userContext.GetCurrentUserId(),
            ActorUserName = userContext.GetCurrentUserName(),
            PayloadJson = payload,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        });
    }

    private static string NormalizeName(string name)
        => string.Join(' ', name.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string MergeLogPayload(Guid mergeRecordId, MergeSnapshot snapshot)
        => JsonSerializer.Serialize(new
        {
            mergeRecordId,
            sourceCustomerId = snapshot.SourceCustomerId,
            identities = snapshot.IdentityIds.Count,
            notes = snapshot.NoteIds.Count,
            reminders = snapshot.ReminderIds.Count,
            tagLinks = snapshot.TagLinkIds.Count,
            phoneSuggestions = snapshot.PhoneSuggestionIds.Count,
            opportunities = snapshot.OpportunityIds.Count
        }, JsonOpts);

    private sealed class MergeSnapshot
    {
        public Guid SourceCustomerId { get; set; }
        public string SourceDisplayName { get; set; } = string.Empty;
        public string? SourcePhoneE164 { get; set; }
        public DateTime SourceCreatedAt { get; set; }
        public string? SourceCreatedBy { get; set; }
        public string? KeptPhoneBefore { get; set; }
        public List<Guid> IdentityIds { get; set; } = [];
        public List<Guid> NoteIds { get; set; } = [];
        public List<Guid> ReminderIds { get; set; } = [];
        public List<Guid> TagLinkIds { get; set; } = [];
        public List<Guid> PhoneSuggestionIds { get; set; } = [];
        /// <summary>Thiếu trong snapshot cũ (trước CRM-005) → rỗng: tách bản ghi cũ không đụng cơ hội.</summary>
        public List<Guid> OpportunityIds { get; set; } = [];
        public List<Guid> StaffDeletionCopyIds { get; set; } = [];
    }
}
