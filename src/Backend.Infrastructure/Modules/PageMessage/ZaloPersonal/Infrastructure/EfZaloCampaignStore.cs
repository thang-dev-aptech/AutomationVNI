using Backend.Data;
using Backend.Modules.PageMessage.Domain.ZaloPersonal;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Backend.Modules.SocialChannel.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Chiến dịch: nháp và người nhận. Mọi hàm ghi chạy trong khung khoá kênh của kho gửi (dùng chung một DbContext).
/// Thứ tự khoá: kênh, khách, khoá mục, rồi hội thoại, lượt, mục.
/// </summary>
public sealed partial class EfZaloCampaignStore(AppDbContext db, TimeProvider clock, EfZaloPersonalSendStore send,
    IZaloPersonalSendProtector protector, ZaloPersonalSendLedger ledger, IOptions<ZaloPersonalSendOptions> sendOptions,
    IOptions<ZaloCampaignOptions> campaignOptions, IZaloCampaignCrmPort crm) : IZaloCampaignStore
{
    private const int MaxName = 200, MaxFallbackName = 100, MaxItemName = 300;
    private const string RequestIndex = "IX_ZaloCampaigns_CreatorUserId_RequestId";
    private const string GroupPrefix = "zalo-group:", DirectPrefix = "zalo-direct:";

    private readonly ZaloPersonalSendOptions sendSettings = sendOptions.Value;
    private readonly ZaloCampaignOptions settings = campaignOptions.Value;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Một người sẽ nhận, theo đúng những gì đọc được ở lần tìm này.</summary>
    private sealed record Candidate(Guid ConversationId, bool IsGroup, string? Name, Guid? CustomerId, bool Sendable, bool NoContact);

    /// <param name="Rejected">Có người chọn đích danh không gửi được.</param>
    private sealed record Resolution(IReadOnlyList<Candidate> Items, bool Rejected)
    {
        public Guid[] CustomerIds => Items.Where(x => x.CustomerId is not null).Select(x => x.CustomerId!.Value).Distinct().ToArray();

        /// <summary>Ánh xạ hội thoại → khách giống hệt: không khách nào mất, đổi hay mới xuất hiện.</summary>
        public bool SameCustomers(Resolution other)
        {
            var mine = Customers();
            var theirs = other.Customers();
            return mine.Count == theirs.Count && mine.All(x => theirs.TryGetValue(x.Key, out var id) && id == x.Value);
        }

        private Dictionary<Guid, Guid> Customers()
            => Items.Where(x => x.CustomerId is not null).ToDictionary(x => x.ConversationId, x => x.CustomerId!.Value);
    }

    public async Task<ZaloCampaignSetup> SetupAsync(CancellationToken ct)
    {
        var accounts = await db.SocialChannels.AsNoTracking()
            .Where(x => x.ChannelType == SocialChannelType.ZaloPersonal && x.IsActive && !x.IsDeleted)
            .OrderBy(x => x.PageName)
            .Select(x => new ZaloCampaignAccount(x.Id, x.PageName,
                db.ZaloPersonalSendStates.Any(s => s.SocialChannelId == x.Id && s.Enabled)))
            .ToListAsync(ct);
        return new(settings.EffectiveMode, accounts, ZaloCampaignRules.LimitFor(sendSettings.DailyLimit));
    }

    public async Task<IReadOnlyList<ZaloCampaignRecipient>> RecipientsAsync(Guid channelId, bool groups, string? q, CancellationToken ct)
    {
        if (!settings.Allows(groups)) return [];
        var chats = (await ZaloPersonalSendGate.ReceivedChats(db, channelId).Where(x => x.IsGroup == groups)
                .Select(x => new { x.ThreadId, x.Name }).ToListAsync(ct))
            .GroupBy(x => x.ThreadId).ToDictionary(x => (groups ? GroupPrefix : DirectPrefix) + x.Key, x => x.First().Name);
        var keys = chats.Keys.ToList();
        var conversations = await db.PageConversations.AsNoTracking()
            .Where(x => x.SocialChannelId == channelId && !x.IsDeleted && keys.Contains(x.ExternalConversationId))
            .Select(x => new
            {
                x.Id, x.ExternalConversationId, x.ParticipantExternalId, x.GroupName, x.ParticipantName, x.ParticipantAvatarUrl,
            }).ToListAsync(ct);
        var customers = await crm.CustomersAsync(channelId, conversations.Select(x => x.ParticipantExternalId).ToList(), ct);
        var term = q?.Trim();
        return conversations.Where(x => sendSettings.Allows(x.Id))
            .Select(x => new ZaloCampaignRecipient(x.Id,
                FrozenName(groups, x.GroupName, x.ParticipantName, customers.GetValueOrDefault(x.ParticipantExternalId)?.Name)
                    ?? chats[x.ExternalConversationId],
                x.ParticipantAvatarUrl))
            .Where(x => string.IsNullOrEmpty(term) || x.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ConversationId)
            .Take(ZaloCampaignRules.MaxRecipients).ToList();
    }

    public async Task<IReadOnlyList<ZaloCampaignTag>> TagsAsync(Guid channelId, CancellationToken ct)
    {
        // Thẻ "Không liên hệ Zalo" không phải cách chọn người nhận.
        var tags = await crm.TagsAsync(ct);
        var counts = (await crm.TaggedAsync(channelId, tags.Select(x => x.Id).ToArray(), ct))
            .GroupBy(x => x.TagId).ToDictionary(x => x.Key, x => x.Select(row => row.ConversationId).Distinct().Count());
        return tags.Where(x => counts.ContainsKey(x.Id)).Select(x => new ZaloCampaignTag(x.Id, x.Name, counts[x.Id])).ToList();
    }

    public async Task<ZaloCampaignResult<Guid>> CreateAsync(ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId,
        CancellationToken ct)
    {
        if (settings.EffectiveMode == ZaloCampaignOptions.Off) return Refuse(ZaloCampaignErrors.ChienDichTat);
        if (await FindRequestAsync(userId, form.RequestId, ct) is { } known) return new(null, known);

        DropNul(form);
        var name = form.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) return Refuse(ZaloCampaignErrors.ThieuTen);
        // Kiểm và mã hoá ảnh trước khi khoá kênh: ảnh có thể tới 8 MB.
        ZaloCampaignImageModel? packed = null;
        if (image is not null && (packed = Pack(image)) is null) return Refuse(ZaloCampaignErrors.SaiAnh);
        if (CheckContent(form, packed is not null, Utc(form.StartAt)) is { } invalid) return invalid;
        if (CheckGroupsOnly(form) is { } restricted) return restricted;

        Resolution? first = null;
        try
        {
            return await send.InChannelAsync<ZaloCampaignResult<Guid>>(form.ChannelId, async () =>
            {
                if (await FindRequestAsync(userId, form.RequestId, ct) is { } existing) return (new(null, existing), false);
                if (await AccountNameAsync(form.ChannelId, ct) is not { } account)
                    return (Refuse(ZaloCampaignErrors.TaiKhoanKhongDungDuoc), false);
                var found = await ResolveAsync(form, ct);
                if (!found.SameCustomers(first!)) return (Refuse(ZaloCampaignErrors.KhachDoi), false);
                if (CheckRecipients(found) is { } refusal) return (refusal, false);

                var now = Now;
                var creator = await StaffNameAsync(userId, ct);
                var campaign = new ZaloCampaignModel
                {
                    Id = Guid.NewGuid(), SocialChannelId = form.ChannelId, RequestId = form.RequestId,
                    Status = ZaloCampaignStatus.Draft, CreatorUserId = userId, CreatorName = creator, AccountName = account,
                    SenderUserId = userId, SenderName = creator, Version = 1, CreatedAt = now,
                };
                Fill(campaign, form, packed is not null, now);
                campaign.Name = Cut(name, MaxName);
                db.ZaloCampaigns.Add(campaign);
                AddItems(campaign, found);
                if (packed is not null)
                {
                    packed.CampaignId = campaign.Id;
                    db.ZaloCampaignImages.Add(packed);
                }
                Audit(campaign, userId, ZaloPersonalAuditActions.TaoChienDich, now);
                await db.SaveChangesAsync(ct);
                return (new(null, campaign.Id), false);
            }, ct, beforeSync: async () =>
            {
                first = await ResolveAsync(form, ct);
                await crm.HoldCustomersAsync(first.CustomerIds, ct);
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: RequestIndex })
        {
            // Cùng yêu cầu gửi hai lần cho hai kênh: không chung khoá, bên tới sau trả mã đã có.
            if (await FindRequestAsync(userId, form.RequestId, ct) is { } existing) return new(null, existing);
            throw;
        }
    }

    public async Task<ZaloCampaignResult<Guid>?> UpdateAsync(Guid id, ZaloCampaignForm form, ZaloPersonalSendUpload? image, Guid userId,
        CancellationToken ct)
    {
        var current = await db.ZaloCampaigns.AsNoTracking().Where(x => x.Id == id)
            .Select(x => new { x.SocialChannelId, x.Status }).SingleOrDefaultAsync(ct);
        if (current is null) return null;
        if (settings.EffectiveMode == ZaloCampaignOptions.Off) return Refuse(ZaloCampaignErrors.ChienDichTat);
        DropNul(form);
        ZaloCampaignImageModel? packed = null;
        if (image is not null && (packed = Pack(image)) is null) return Refuse(ZaloCampaignErrors.SaiAnh);
        return current.Status == ZaloCampaignStatus.Draft
            ? await UpdateDraftAsync(id, current.SocialChannelId, form, packed, userId, ct)
            : await UpdateStartedAsync(id, current.SocialChannelId, form, packed, userId, ct);
    }

    private async Task<ZaloCampaignResult<Guid>?> UpdateDraftAsync(Guid id, Guid oldChannelId, ZaloCampaignForm form,
        ZaloCampaignImageModel? packed, Guid userId, CancellationToken ct)
    {
        var name = form.Name?.Trim() ?? string.Empty;
        if (name.Length == 0) return Refuse(ZaloCampaignErrors.ThieuTen);
        var keepItems = form.KeepRecipients;
        if (!keepItems && CheckGroupsOnly(form) is { } restricted) return restricted;

        Resolution? first = null;
        return await send.InChannelAsync<ZaloCampaignResult<Guid>?>(form.ChannelId, async () =>
        {
            var campaign = await db.ZaloCampaigns.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (campaign is null) return (null, false);
            if (campaign.Status != ZaloCampaignStatus.Draft || campaign.Version != form.Version)
                return (Refuse(ZaloCampaignErrors.DaDoi), false);
            if (await AccountNameAsync(form.ChannelId, ct) is not { } account)
                return (Refuse(ZaloCampaignErrors.TaiKhoanKhongDungDuoc), false);
            var existing = db.ZaloCampaignImages.Where(x => x.CampaignId == id);
            var keep = packed is null && form.KeepImage && campaign.HasImage;
            if (keep && !await existing.AnyAsync(ct)) return (Refuse(ZaloCampaignErrors.SaiAnh), false);
            if (CheckContent(form, packed is not null || keep, Utc(form.StartAt)) is { } invalid) return (invalid, false);
            Resolution? found = null;
            List<ZaloCampaignItemModel> kept = [];
            if (keepItems)
            {
                if (campaign.SocialChannelId != form.ChannelId) return (Refuse(ZaloCampaignErrors.SaiNguoiNhan), false);
                kept = await db.ZaloCampaignItems.Where(x => x.CampaignId == id).ToListAsync(ct);
                if (settings.EffectiveMode == ZaloCampaignOptions.Groups && kept.Any(x => !x.IsGroup))
                    return (Refuse(ZaloCampaignErrors.ChiNhom), false);
            }
            else
            {
                found = await ResolveAsync(form, ct);
                if (!found.SameCustomers(first!)) return (Refuse(ZaloCampaignErrors.KhachDoi), false);
                if (CheckRecipients(found) is { } refusal) return (refusal, false);
            }

            var now = Now;
            if (found is not null) await db.ZaloCampaignItems.Where(x => x.CampaignId == id).ExecuteDeleteAsync(ct);
            if (!keep) await existing.ExecuteDeleteAsync(ct);
            campaign.SocialChannelId = form.ChannelId;
            campaign.AccountName = account;
            Fill(campaign, form, packed is not null || keep, now);
            campaign.Name = Cut(name, MaxName);
            campaign.Version++;
            if (found is not null) AddItems(campaign, found);
            else await RecheckKeptAsync(campaign, kept, ct);
            if (packed is not null)
            {
                packed.CampaignId = id;
                db.ZaloCampaignImages.Add(packed);
            }
            Audit(campaign, userId, ZaloPersonalAuditActions.SuaChienDich, now);
            await db.SaveChangesAsync(ct);
            return (new(null, id), false);
        }, ct, beforeSync: async () =>
        {
            // Giữ người nhận thì không chốt tên lại, nên không cần giữ khách.
            if (!keepItems)
            {
                first = await ResolveAsync(form, ct);
                await crm.HoldCustomersAsync(first.CustomerIds, ct);
            }
            // Đổi tài khoản thì mục cũ thuộc kênh cũ: giữ khoá mục của cả hai kênh, rồi mới tới dòng chiến dịch.
            await ZaloCampaignGate.LockItemsAsync(db, [oldChannelId, form.ChannelId], ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT \"Id\" FROM \"ZaloCampaigns\" WHERE \"Id\" = {id} FOR UPDATE", ct);
        });
    }

    /// <summary>Chiến dịch đã qua nháp: chỉ đổi mẫu, chữ thay tên, ảnh, giờ, hạn; rồi chờ xác nhận lại.</summary>
    private async Task<ZaloCampaignResult<Guid>?> UpdateStartedAsync(Guid id, Guid channelId, ZaloCampaignForm form,
        ZaloCampaignImageModel? packed, Guid userId, CancellationToken ct)
        => await send.InChannelAsync<ZaloCampaignResult<Guid>?>(channelId, async () =>
        {
            var campaign = await db.ZaloCampaigns.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.SocialChannelId == channelId, ct);
            if (campaign is null) return (null, false);
            if (campaign.Status == ZaloCampaignStatus.Draft || campaign.Version != form.Version)
                return (Refuse(ZaloCampaignErrors.DaDoi), false);
            var now = Now;
            var done = campaign.Status == ZaloCampaignStatus.Done;
            var editable = campaign.Status switch
            {
                ZaloCampaignStatus.Active => campaign.StartAt > now,
                ZaloCampaignStatus.Paused => true,
                ZaloCampaignStatus.Done => await Resendable(id).AnyAsync(ct),
                _ => false,
            };
            if (!editable) return (Refuse(ZaloCampaignErrors.KhongSuaDuoc), false);
            var existing = db.ZaloCampaignImages.Where(x => x.CampaignId == id);
            var keep = packed is null && form.KeepImage && campaign.HasImage;
            if (keep && !await existing.AnyAsync(ct)) return (Refuse(ZaloCampaignErrors.SaiAnh), false);
            var hasImage = packed is not null || keep;
            if (CheckContent(form, hasImage, Utc(form.StartAt)) is { } invalid) return (invalid, false);

            if (done)
            {
                await RefreshResultsAsync(channelId, id, ct);
                if (!await Resendable(id).AnyAsync(ct)) return (Refuse(ZaloCampaignErrors.KhongSuaDuoc), false);
            }

            // Xét trước khi ghi: sửa mà mọi người còn lại đều quá dài thì chiến dịch sẽ kết thúc và hết đường sửa.
            var template = form.Template ?? string.Empty;
            var fallback = Cut(form.FallbackName?.Trim() ?? string.Empty, MaxFallbackName);
            var attempts = db.ZaloPersonalSendAttempts;
            var candidates = await db.ZaloCampaignItems.AsNoTracking().Where(x => x.CampaignId == id && (
                    x.Status == ZaloCampaignItemStatus.Waiting
                    || x.Status == ZaloCampaignItemStatus.Excluded && x.Reason == ZaloCampaignItemReasons.QuaDai
                    || x.Status == ZaloCampaignItemStatus.Sending && attempts.Any(a => a.Id == x.AttemptId && a.IsCampaign
                        && a.Status == ZaloPersonalSendStatus.Waiting)
                    || done && x.Status == ZaloCampaignItemStatus.Failed && !x.EverUnknown && !x.Gone))
                .Select(x => x.Name).ToListAsync(ct);
            if (candidates.Count > 0 && candidates.All(x => ZaloCampaignTemplate.Compose(template, x, fallback, campaign.CreatorName,
                    campaign.AccountName, hasImage) is null))
                return (Refuse(ZaloCampaignErrors.QuaDai), false);

            db.ChangeTracker.Clear();
            campaign = await db.ZaloCampaigns.SingleAsync(x => x.Id == id, ct);
            if (!keep) await existing.ExecuteDeleteAsync(ct);
            Fill(campaign, form, hasImage, now);
            campaign.Version++;
            if (packed is not null)
            {
                packed.CampaignId = id;
                db.ZaloCampaignImages.Add(packed);
            }
            Audit(campaign, userId, ZaloPersonalAuditActions.SuaChienDich, now);
            await ZaloCampaignLedger.PauseAsync(db, campaign, ZaloCampaignPause.ChoXacNhan, null, now, ct);
            if (done) await RequeueFailedAsync(campaign, takeTooLong: true, ct);
            await RecheckLengthsAsync(campaign, ct);
            return (new(null, id), true);
        }, ct);

    /// <summary>Nhật ký chỉ ghi người, giờ, kênh; không có nội dung.</summary>
    private void Audit(ZaloCampaignModel campaign, Guid actor, string action, DateTime at)
        => db.ZaloPersonalAuditEntries.Add(new ZaloPersonalAuditEntryModel
        { Id = Guid.NewGuid(), At = at, ActorUserId = actor, Action = action, SocialChannelId = campaign.SocialChannelId });

    /// <summary>Mục gửi lại được.</summary>
    private IQueryable<ZaloCampaignItemModel> Resendable(Guid campaignId) => db.ZaloCampaignItems
        .Where(x => x.CampaignId == campaignId && x.Status == ZaloCampaignItemStatus.Failed && !x.EverUnknown && !x.Gone);

    /// <summary>Khớp lại một lần với bản tin đã lưu rồi đưa kết quả vào mục, trước khi lấy mục gửi lại.</summary>
    private async Task RefreshResultsAsync(Guid channelId, Guid campaignId, CancellationToken ct)
    {
        var conversations = await (from item in db.ZaloCampaignItems
                                   join attempt in db.ZaloPersonalSendAttempts on (Guid?)item.Id equals attempt.CampaignItemId
                                   where item.CampaignId == campaignId && attempt.EncryptedText != null
                                   select item.PageConversationId).Distinct().ToListAsync(ct);
        foreach (var conversation in conversations.Order()) await ledger.RematchAsync(conversation, ct);
        db.ChangeTracker.Clear();
        await new ZaloCampaignLedger(db, clock).SyncAsync(channelId, ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>
    /// Đưa các mục gửi lại được về "Đang chờ", với đủ 24 giờ chờ mới. Gọi <see cref="RefreshResultsAsync"/> trước.
    /// Không lấy được mục nào thì không ghi gì.
    /// </summary>
    /// <param name="campaign">Mẫu, chữ thay tên và ảnh dùng để xét độ dài lấy từ đây.</param>
    /// <param name="takeTooLong">Sửa: lấy cả mục quá dài (bước xét độ dài sau đó sẽ bỏ ra). Gửi lại: để nguyên "Không gửi được".</param>
    private async Task<(int Taken, int TooLong)> RequeueFailedAsync(ZaloCampaignModel campaign, bool takeTooLong, CancellationToken ct)
    {
        var items = await Resendable(campaign.Id).ToListAsync(ct);
        int taken = 0, tooLong = 0;
        foreach (var item in items)
        {
            if (!takeTooLong && Compose(campaign, item.Name) is null)
            {
                item.Reason = ZaloCampaignItemReasons.QuaDai;
                tooLong++;
                continue;
            }
            item.Status = ZaloCampaignItemStatus.Waiting;
            item.Reason = null;
            item.AttemptId = null;
            item.FirstUnreceivedAt = null;
            item.SentAt = null;
            taken++;
        }
        if (taken > 0) await db.SaveChangesAsync(ct);
        else foreach (var item in items) db.Entry(item).State = EntityState.Detached;
        return (taken, tooLong);
    }

    /// <summary>Sau khi sửa: xét lại độ dài của mục đang chờ và mục đã bỏ ra vì quá dài.</summary>
    private async Task RecheckLengthsAsync(ZaloCampaignModel campaign, CancellationToken ct)
    {
        var items = await db.ZaloCampaignItems.Where(x => x.CampaignId == campaign.Id && (x.Status == ZaloCampaignItemStatus.Waiting
            || x.Status == ZaloCampaignItemStatus.Excluded && x.Reason == ZaloCampaignItemReasons.QuaDai)).ToListAsync(ct);
        foreach (var item in items)
        {
            var fits = Compose(campaign, item.Name) is not null;
            item.Status = fits ? ZaloCampaignItemStatus.Waiting : ZaloCampaignItemStatus.Excluded;
            item.Reason = fits ? null : ZaloCampaignItemReasons.QuaDai;
        }
        await db.SaveChangesAsync(ct);
    }

    private static string? Compose(ZaloCampaignModel campaign, string? name) => ZaloCampaignTemplate.Compose(campaign.Template, name,
        campaign.FallbackName, campaign.CreatorName, campaign.AccountName, campaign.HasImage);

    private static ZaloCampaignResult<Guid> Refuse(string error, IReadOnlyList<string>? details = null) => new(error, default, details);

    /// <summary>Cắt theo giới hạn cột, không cắt đôi một biểu tượng (cặp surrogate).</summary>
    private static string Cut(string value, int length) => value.Length <= length ? value
        : value[..(char.IsHighSurrogate(value[length - 1]) ? length - 1 : length)];

    /// <summary>Postgres không lưu được ký tự NUL.</summary>
    private static string? NoNul(string? value) => value?.Replace("\0", string.Empty);

    private static void DropNul(ZaloCampaignForm form)
    {
        form.Name = NoNul(form.Name)!;
        form.Template = NoNul(form.Template)!;
        form.FallbackName = NoNul(form.FallbackName)!;
    }

    private static DateTime? Utc(DateTime? value) => value is not { } at ? null : at.Kind switch
    {
        DateTimeKind.Utc => at,
        DateTimeKind.Local => at.ToUniversalTime(),
        _ => DateTime.SpecifyKind(at, DateTimeKind.Utc),
    };

    /// <summary>Mẫu, giờ gửi và hạn ngừng. Null: hợp lệ.</summary>
    private ZaloCampaignResult<Guid>? CheckContent(ZaloCampaignForm form, bool hasImage, DateTime? startAt)
    {
        var template = form.Template ?? string.Empty;
        var unknown = ZaloCampaignTemplate.UnknownTokens(template);
        if (unknown.Count > 0) return Refuse(ZaloCampaignErrors.SaiBien, unknown);
        if (!hasImage && string.IsNullOrWhiteSpace(template)) return Refuse(ZaloCampaignErrors.SaiNoiDung);
        if (form.FromMinute < 0 || form.ToMinute > 1440 || form.FromMinute >= form.ToMinute) return Refuse(ZaloCampaignErrors.SaiGio);
        // Giờ hẹn sát ngày tối đa làm phép tính ngày của trang chi tiết bị tràn.
        if (startAt > Now.AddYears(10)) return Refuse(ZaloCampaignErrors.SaiGio);
        var stop = Utc(form.StopAfter);
        return stop <= Now || stop <= startAt ? Refuse(ZaloCampaignErrors.SaiHanNgung) : null;
    }

    private ZaloCampaignResult<Guid>? CheckGroupsOnly(ZaloCampaignForm form)
        => settings.EffectiveMode == ZaloCampaignOptions.Groups && (form.DirectIds is { Length: > 0 } || form.TagIds is { Length: > 0 })
            ? Refuse(ZaloCampaignErrors.ChiNhom) : null;

    private static ZaloCampaignResult<Guid>? CheckRecipients(Resolution found)
        => found.Rejected ? Refuse(ZaloCampaignErrors.SaiNguoiNhan)
            : found.Items.Count == 0 ? Refuse(ZaloCampaignErrors.KhongCoNguoiNhan)
            : found.Items.Count > ZaloCampaignRules.MaxRecipients ? Refuse(ZaloCampaignErrors.QuaNhieuNguoi)
            : null;

    private void Fill(ZaloCampaignModel campaign, ZaloCampaignForm form, bool hasImage, DateTime now)
    {
        campaign.Template = form.Template ?? string.Empty;
        campaign.FallbackName = Cut(form.FallbackName?.Trim() ?? string.Empty, MaxFallbackName);
        campaign.HasImage = hasImage;
        campaign.StartAt = Utc(form.StartAt);
        campaign.FromMinute = form.FromMinute;
        campaign.ToMinute = form.ToMinute;
        campaign.StopAfter = Utc(form.StopAfter);
        campaign.UpdatedAt = now;
    }

    /// <summary>
    /// Sửa nháp mà giữ người nhận: cùng các dòng, cùng tên đã chốt; chỉ xét lại chat còn nhận được, thẻ "Không liên hệ Zalo" và chữ ghép.
    /// Dòng mà hội thoại đã mất thì để nguyên.
    /// </summary>
    private async Task RecheckKeptAsync(ZaloCampaignModel campaign, List<ZaloCampaignItemModel> items, CancellationToken ct)
    {
        var channelId = campaign.SocialChannelId;
        var ids = items.Select(x => x.PageConversationId).ToList();
        var chats = await db.PageConversations.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.SocialChannelId == channelId && !x.IsDeleted)
            .ToDictionaryAsync(x => x.Id, x => x.ExternalConversationId, ct);
        var received = await ReceivedKeysAsync(channelId, ct);
        var noContact = await crm.NoContactAsync(ids, ct);
        foreach (var item in items.Where(x => !x.Gone
                     && x.Status is ZaloCampaignItemStatus.Waiting or ZaloCampaignItemStatus.Excluded))
        {
            var sendable = chats.TryGetValue(item.PageConversationId, out var key) && received.Contains(key)
                && sendSettings.Allows(item.PageConversationId);
            item.Reason = ExclusionReason(campaign, noContact.Contains(item.PageConversationId), sendable, item.Name);
            item.Status = item.Reason is null ? ZaloCampaignItemStatus.Waiting : ZaloCampaignItemStatus.Excluded;
        }
    }

    private static string? ExclusionReason(ZaloCampaignModel campaign, bool noContact, bool sendable, string? name)
        => noContact ? ZaloPersonalSendReasons.KhongLienHe
            : !sendable ? ZaloPersonalSendReasons.KhongGuiDuoc
            : Compose(campaign, name) is null ? ZaloCampaignItemReasons.QuaDai : null;

    private async Task<HashSet<string>> ReceivedKeysAsync(Guid channelId, CancellationToken ct)
        => (await ZaloPersonalSendGate.ReceivedChats(db, channelId).Select(x => new { x.IsGroup, x.ThreadId }).ToListAsync(ct))
            .Select(x => (x.IsGroup ? GroupPrefix : DirectPrefix) + x.ThreadId).ToHashSet();

    /// <summary>Chốt danh sách và tên của từng người. Người không gửi được vẫn có dòng, để xem trước thấy.</summary>
    private void AddItems(ZaloCampaignModel campaign, Resolution found)
    {
        var position = 0;
        foreach (var candidate in found.Items)
        {
            var reason = ExclusionReason(campaign, candidate.NoContact, candidate.Sendable, candidate.Name);
            db.ZaloCampaignItems.Add(new ZaloCampaignItemModel
            {
                Id = Guid.NewGuid(), CampaignId = campaign.Id, SocialChannelId = campaign.SocialChannelId,
                PageConversationId = candidate.ConversationId, IsGroup = candidate.IsGroup, Position = position++, Name = candidate.Name,
                Status = reason is null ? ZaloCampaignItemStatus.Waiting : ZaloCampaignItemStatus.Excluded, Reason = reason,
            });
        }
    }

    /// <summary>Người nhận theo thứ tự: nhóm, từng người, rồi theo thẻ xếp theo tên. Số truy vấn không phụ thuộc số người.</summary>
    private async Task<Resolution> ResolveAsync(ZaloCampaignForm form, CancellationToken ct)
    {
        var channelId = form.ChannelId;
        var groupIds = (form.GroupIds ?? []).Distinct().ToList();
        var directIds = (form.DirectIds ?? []).Distinct().ToList();
        var tagged = form.TagIds is { Length: > 0 } tagIds
            ? (await crm.TaggedAsync(channelId, tagIds, ct)).Select(x => x.ConversationId).Distinct().ToList() : [];
        var ids = groupIds.Concat(directIds).Concat(tagged).Distinct().ToList();

        var conversations = await db.PageConversations.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.SocialChannelId == channelId && !x.IsDeleted)
            .Select(x => new { x.Id, x.ExternalConversationId, x.ParticipantExternalId, x.GroupName, x.ParticipantName })
            .ToDictionaryAsync(x => x.Id, ct);
        var customers = await crm.CustomersAsync(channelId, conversations.Values.Select(x => x.ParticipantExternalId).ToList(), ct);
        var received = await ReceivedKeysAsync(channelId, ct);
        var noContact = await crm.NoContactAsync(ids, ct);

        Candidate? Read(Guid id)
        {
            if (!conversations.TryGetValue(id, out var row)) return null;
            var group = row.ExternalConversationId.StartsWith(GroupPrefix, StringComparison.Ordinal);
            var customer = customers.GetValueOrDefault(row.ParticipantExternalId);
            return new(id, group, FrozenName(group, row.GroupName, row.ParticipantName, customer?.Name), customer?.Id,
                received.Contains(row.ExternalConversationId) && sendSettings.Allows(id), noContact.Contains(id));
        }

        var rejected = false;
        var items = new List<Candidate>();
        foreach (var (chosen, group) in groupIds.Select(x => (x, true)).Concat(directIds.Select(x => (x, false))))
        {
            if (Read(chosen) is { Sendable: true } candidate && candidate.IsGroup == group) items.Add(candidate);
            else rejected = true;
        }
        var chosenIds = items.Select(x => x.ConversationId).ToHashSet();
        items.AddRange(tagged.Where(x => !chosenIds.Contains(x)).Select(Read).OfType<Candidate>()
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.ConversationId));
        return new(items, rejected);
    }

    private static string? FrozenName(bool group, string? groupName, string? participantName, string? customerName)
    {
        var name = group
            ? ZaloCampaignTemplate.RealName(groupName) ?? ZaloCampaignTemplate.RealName(participantName)
            : ZaloCampaignTemplate.RealName(customerName) ?? ZaloCampaignTemplate.RealName(participantName);
        return name is null ? null : Cut(name, MaxItemName);
    }

    private Task<Guid?> FindRequestAsync(Guid userId, Guid requestId, CancellationToken ct)
        => db.ZaloCampaigns.AsNoTracking().Where(x => x.CreatorUserId == userId && x.RequestId == requestId)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);

    /// <summary>Tên tài khoản; null: không phải Zalo cá nhân đang hoạt động, hoặc đang xoá dữ liệu.</summary>
    private Task<string?> AccountNameAsync(Guid channelId, CancellationToken ct)
        => db.SocialChannels.AsNoTracking().Where(c => c.Id == channelId && c.ChannelType == SocialChannelType.ZaloPersonal
                && c.IsActive && !c.IsDeleted && !db.ZaloPersonalPurgeJobs
                    .Any(j => j.SocialChannelId == c.Id && j.Status != ZaloPersonalPurgeStatus.Done))
            .Select(x => (string?)x.PageName).SingleOrDefaultAsync(ct);

    private async Task<string> StaffNameAsync(Guid userId, CancellationToken ct)
    {
        var staff = await db.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.FullName, x.UserName }).SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(staff?.FullName) ? staff?.UserName ?? string.Empty : staff.FullName;
    }

    private ZaloCampaignImageModel? Pack(ZaloPersonalSendUpload upload)
        => ZaloPersonalSendRules.ImageExtension(upload) is not { } extension ? null : new()
        {
            Extension = extension, Width = upload.Width, Height = upload.Height, Size = upload.Content.Length,
            EncryptedContent = protector.Protect(upload.Content),
        };
}
