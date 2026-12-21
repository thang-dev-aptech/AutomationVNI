using System.Globalization;
using System.Text;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.Customers.Application;

/// <summary>Timeline, ghi chú, tạo tay, CSV, xoá — phần care của CRM-CUSTOMER-01.</summary>
public class CrmCustomerCareService(
    ICrmCustomerStore store,
    ICrmCustomerTimelineQueries timeline,
    ICrmCustomerNotesStore notesStore,
    ICrmCustomerCsvQueries csv,
    ICrmCustomerDeleteStore deleteStore,
    IUserContext userContext,
    CrmCustomerService customers,
    ICrmOpportunityLinks opportunityLinks)
{
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly TimeZoneInfo VietnamTz = CrmVietnamTime.Zone;

    public async Task<CrmCustomerDetailResponse> CreateManualAsync(
        CreateCrmCustomerRequest request, CancellationToken ct = default)
    {
        var name = (request.DisplayName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Tên khách bắt buộc");

        string? phone = null;
        if (!string.IsNullOrWhiteSpace(request.PhoneE164))
        {
            phone = VietnamesePhoneNormalizer.TryNormalize(request.PhoneE164)
                    ?? throw new InvalidOperationException("Số điện thoại không hợp lệ");
            var dup = await store.PhoneExistsAsync(phone, exceptCustomerId: null, ct);
            if (dup)
                throw new InvalidOperationException("Số điện thoại đã thuộc khách khác — hãy gộp hồ sơ");
        }

        var entity = new CrmCustomerModel
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            PhoneE164 = phone,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        store.StageCustomer(entity);
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(entity.Id, "Create", name, ct);
        return (await customers.GetAsync(entity.Id, ct))!;
    }

    public async Task<CrmCustomerDetailResponse?> UpdateAsync(
        Guid id, UpdateCrmCustomerRequest request, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        var entity = await store.FindActiveCustomerForUpdateAsync(id, ct);
        if (entity is null) return null;

        var name = (request.DisplayName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Tên khách bắt buộc");

        string? phone = entity.PhoneE164;
        if (request.PhoneE164 is not null)
        {
            if (string.IsNullOrWhiteSpace(request.PhoneE164))
                phone = null;
            else
            {
                phone = VietnamesePhoneNormalizer.TryNormalize(request.PhoneE164)
                        ?? throw new InvalidOperationException("Số điện thoại không hợp lệ");
                var dup = await store.PhoneExistsAsync(phone, id, ct);
                if (dup)
                    throw new InvalidOperationException("Số điện thoại đã thuộc khách khác");
            }
        }

        var previousPhone = entity.PhoneE164;
        if (request.PhoneE164 is not null && previousPhone != phone)
        {
            if (!string.IsNullOrWhiteSpace(phone))
            {
                var promotedRows = await store.ListPhoneSuggestionsForNumberAsync(id, phone, ct);
                foreach (var row in promotedRows.Where(x => !x.IsDeleted))
                {
                    row.IsDismissed = true;
                    row.UpdatedAt = DateTime.UtcNow;
                    row.UpdatedBy = userContext.GetCurrentUserName();
                }
            }

            // Manual correction or clearing removes the old primary; only explicit promotion keeps it as another phone.
            if (!string.IsNullOrWhiteSpace(previousPhone))
            {
                var oldRows = await store.ListPhoneSuggestionsForNumberAsync(id, previousPhone, ct);
                var now = DateTime.UtcNow;
                var actor = userContext.GetCurrentUserName();
                var oldRow = oldRows.FirstOrDefault(x => !x.IsDeleted);
                if (oldRow is not null)
                {
                    oldRow.IsDeleted = true;
                    oldRow.IsDismissed = true;
                    oldRow.DeletedByStaff = true;
                    oldRow.DeletedAt = now;
                    oldRow.DeletedBy = actor;
                    oldRow.UpdatedAt = now;
                    oldRow.UpdatedBy = actor;
                }
                else
                {
                    store.StagePhoneSuggestion(new CrmCustomerPhoneSuggestionModel
                    {
                        Id = Guid.NewGuid(), CrmCustomerId = id, PhoneE164 = previousPhone,
                        IsDeleted = true, IsDismissed = true, DeletedAt = now, DeletedBy = actor,
                        DeletedByStaff = true,
                        CreatedAt = now, CreatedBy = actor
                    });
                }
            }
        }

        entity.DisplayName = name;
        if (request.PhoneE164 is not null) entity.PhoneE164 = phone;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(id, "Update", $"{name}|{phone}", ct);
        await tx.CommitAsync(ct);
        return await customers.GetAsync(id, ct);
    }

    /// <summary>
    /// Xoá mềm khách cùng mọi cơ hội chưa xoá của khách, người theo dõi các cơ hội đó và identity của khách, trong một transaction
    /// (quyết định PCS: cơ hội không được sống lâu hơn khách). Audit chỉ ghi ID và số lượng.
    /// </summary>
    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        var entity = await store.FindActiveCustomerAsync(id, ct)
                     ?? throw new KeyNotFoundException("Khách không tồn tại");
        var now = DateTime.UtcNow;
        var actor = userContext.GetCurrentUserName();
        entity.IsDeleted = true;
        entity.DeletedAt = now;
        entity.DeletedBy = actor;
        entity.UpdatedAt = now;

        var impact = await deleteStore.SoftDeleteRelatedDataAsync(id, now, actor, ct);
        customers.StageLog(id, "SoftDelete",
            DeletePayload(id, impact.OpportunityIds, impact.WatcherCount, impact.IdentityCount));
        await store.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Xoá hẳn khách cùng dữ liệu CRM của khách, mọi cơ hội của khách (kể cả đã xoá mềm) và người theo dõi các cơ
    /// hội đó. Chỉ đụng bản ghi thuộc đúng khách này.
    /// </summary>
    public async Task HardDeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await store.BeginTransactionAsync(ct);
        var entity = await deleteStore.FindCustomerForHardDeleteAsync(id, ct)
                     ?? throw new KeyNotFoundException("Khách không tồn tại");

        var impact = await deleteStore.HardDeleteCustomerDataAsync(entity, ct);
        // Log sau khi xoá khách: gắn CrmCustomerId = null, payload chỉ giữ ID và số lượng.
        customers.StageLog(null, "HardDelete",
            DeletePayload(id, impact.OpportunityIds, impact.WatcherCount, impact.IdentityCount));
        await store.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static string DeletePayload(
        Guid customerId, IReadOnlyList<Guid> opportunityIds, int watchers, int identities)
        => System.Text.Json.JsonSerializer.Serialize(new
        {
            customerId,
            opportunityIds,
            opportunityCount = opportunityIds.Count,
            watcherCount = watchers,
            identityCount = identities
        });

    public async Task<IReadOnlyList<CrmCustomerNoteResponse>> ListNotesAsync(
        Guid customerId, CancellationToken ct = default)
    {
        await EnsureCustomerAsync(customerId, ct);
        return await notesStore.ListAsync(customerId, ct);
    }

    public async Task<CrmCustomerNoteResponse> AddNoteAsync(
        Guid customerId, CreateCrmCustomerNoteRequest request, CancellationToken ct = default)
    {
        await EnsureCustomerAsync(customerId, ct);
        var body = (request.Body ?? "").Trim();
        if (string.IsNullOrWhiteSpace(body))
            throw new InvalidOperationException("Nội dung ghi chú bắt buộc");
        await opportunityLinks.EnsureLinkableAsync(request.CrmOpportunityId, customerId, ct);

        var note = new CrmCustomerNoteModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerId,
            CrmOpportunityId = request.CrmOpportunityId,
            Body = body,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName()
        };
        notesStore.StageNote(note);
        await opportunityLinks.TouchActivityAsync(note.CrmOpportunityId, ct);
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "AddNote", note.Id.ToString(), ct);
        return ToNote(note);
    }

    public async Task<CrmCustomerNoteResponse?> UpdateNoteAsync(
        Guid customerId, Guid noteId, UpdateCrmCustomerNoteRequest request, CancellationToken ct = default)
    {
        var note = await notesStore.FindActiveAsync(customerId, noteId, ct);
        if (note is null) return null;
        var body = (request.Body ?? "").Trim();
        if (string.IsNullOrWhiteSpace(body))
            throw new InvalidOperationException("Nội dung ghi chú bắt buộc");
        note.Body = body;
        note.UpdatedAt = DateTime.UtcNow;
        note.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "UpdateNote", noteId.ToString(), ct);
        return ToNote(note);
    }

    public async Task SoftDeleteNoteAsync(Guid customerId, Guid noteId, CancellationToken ct = default)
    {
        var note = await notesStore.FindActiveAsync(customerId, noteId, ct)
            ?? throw new KeyNotFoundException("Ghi chú không tồn tại");
        note.IsDeleted = true;
        note.DeletedAt = DateTime.UtcNow;
        note.DeletedBy = userContext.GetCurrentUserName();
        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "DeleteNote", noteId.ToString(), ct);
    }

    public async Task<IReadOnlyList<CrmTimelineItemResponse>> GetTimelineAsync(
        Guid customerId, CancellationToken ct = default, Guid? channelId = null)
    {
        await EnsureCustomerAsync(customerId, ct);
        var identities = await timeline.ListIdentitiesAsync(customerId, ct);
        if (channelId.HasValue) identities = identities.Where(x => x.SocialChannelId == channelId.Value).ToList();

        var items = new List<CrmTimelineItemResponse>();
        var channelIds = identities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channelNames = await timeline.GetChannelNamesAsync(channelIds, ct);

        foreach (var idn in identities)
        {
            var conversations = await timeline.ListConversationIdsAsync(idn.SocialChannelId, idn.ExternalId, ct);

            if (conversations.Count > 0)
            {
                var messages = await timeline.ListMessagesAsync(conversations, ct);
                foreach (var m in messages.Where(x => !channelId.HasValue || x.SocialChannelId == channelId.Value))
                {
                    items.Add(new CrmTimelineItemResponse
                    {
                        Kind = m.IsFromPage ? "page-message" : "customer-message",
                        At = m.SentAt ?? m.CreatedAt,
                        Title = m.IsFromPage ? "Tin trang gửi" : "Tin khách gửi",
                        Body = m.Text,
                        RefId = m.Id,
                        SocialChannelId = m.SocialChannelId,
                        ChannelName = channelNames.GetValueOrDefault(m.SocialChannelId)
                    });
                }

                var msgLogs = await timeline.ListMessageActionsAsync(conversations, ct);
                foreach (var log in msgLogs)
                {
                    items.Add(new CrmTimelineItemResponse
                    {
                        Kind = log.ActionType == MessageActionType.Assign ? "assign" : "status",
                        At = log.CreatedAt,
                        Title = log.ActionType == MessageActionType.Assign
                            ? "Đổi người phụ trách (tin nhắn)"
                            : "Đổi trạng thái (tin nhắn)",
                        Body = log.PayloadJson,
                        RefId = log.Id,
                        Actor = log.ActorUserName,
                        SocialChannelId = idn.SocialChannelId,
                        ChannelName = channelNames.GetValueOrDefault(idn.SocialChannelId)
                    });
                }
            }

            var comments = await timeline.ListCommentsAsync(idn.SocialChannelId, idn.ExternalId, ct);
            foreach (var c in comments.Where(x => !channelId.HasValue || x.SocialChannelId == channelId.Value))
            {
                items.Add(new CrmTimelineItemResponse
                {
                    Kind = "comment",
                    At = c.CommentedAt ?? c.CreatedAt,
                    Title = "Bình luận",
                    Body = c.Message,
                    RefId = c.Id,
                    SocialChannelId = c.SocialChannelId,
                    ChannelName = channelNames.GetValueOrDefault(c.SocialChannelId)
                });
            }

            var commentIds = comments.Select(x => x.Id).ToList();
            if (commentIds.Count > 0)
            {
                var cLogs = await timeline.ListCommentActionsAsync(commentIds, ct);
                foreach (var log in cLogs)
                {
                    items.Add(new CrmTimelineItemResponse
                    {
                        Kind = "comment-action",
                        At = log.CreatedAt,
                        Title = CommentActionTimelineTitle(log.ActionType),
                        Body = log.PayloadJson,
                        RefId = log.Id,
                        Actor = log.ActorUserName,
                        SocialChannelId = idn.SocialChannelId,
                        ChannelName = channelNames.GetValueOrDefault(idn.SocialChannelId)
                    });
                }
            }
        }

        var notes = await timeline.ListNotesAsync(customerId, ct);
        foreach (var n in notes)
        {
            items.Add(new CrmTimelineItemResponse
            {
                Kind = "note",
                At = n.CreatedAt,
                Title = "Ghi chú",
                Body = n.Body,
                RefId = n.Id,
                Actor = n.CreatedBy
            });
        }

        var custLogs = await timeline.ListCustomerChangesAsync(customerId, ct);
        foreach (var log in custLogs)
        {
            items.Add(new CrmTimelineItemResponse
            {
                Kind = "customer-change",
                At = log.CreatedAt,
                Title = CustomerChangeTimelineTitle(log.ActionType),
                Body = channelId.HasValue ? null : log.PayloadJson,
                RefId = log.Id,
                Actor = log.ActorUserName
            });
        }

        return items.OrderByDescending(x => x.At).ToList();
    }

    /// <summary>Đọc và đóng stream CSV khi hoàn tất phân tích.</summary>
    public async Task<CrmCsvPreviewResponse> PreviewCsvAsync(Stream content, long length, CancellationToken ct = default)
    {
        var rows = await ParseCsvRowsAsync(content, length, ct);
        return new CrmCsvPreviewResponse
        {
            TotalRows = rows.Count,
            CreateCount = rows.Count(r => r.Status == "create"),
            DuplicatePhoneCount = rows.Count(r => r.Status == "duplicate_phone"),
            InvalidCount = rows.Count(r => r.Status == "invalid"),
            Rows = rows
        };
    }

    /// <summary>Đọc và đóng stream CSV trước khi mở transaction nhập.</summary>
    public async Task<CrmCsvCommitResponse> CommitCsvAsync(Stream content, long length, CancellationToken ct = default)
    {
        var rows = await ParseCsvRowsAsync(content, length, ct);
        var result = new CrmCsvCommitResponse
        {
            Invalid = rows.Count(r => r.Status == "invalid"),
            SkippedDuplicatePhone = rows.Count(r => r.Status == "duplicate_phone")
        };

        await using var tx = await store.BeginTransactionAsync(ct);
        foreach (var row in rows.Where(r => r.Status == "create"))
        {
            var entity = new CrmCustomerModel
            {
                Id = Guid.NewGuid(),
                DisplayName = row.DisplayName,
                PhoneE164 = row.PhoneE164,
                CreatedAt = DateTime.UtcNow,
                CreatedBy = userContext.GetCurrentUserName()
            };
            store.StageCustomer(entity);
            if (!string.IsNullOrWhiteSpace(row.Note))
            {
                notesStore.StageNote(new CrmCustomerNoteModel
                {
                    Id = Guid.NewGuid(),
                    CrmCustomerId = entity.Id,
                    Body = row.Note!,
                    CreatedAt = DateTime.UtcNow,
                    CreatedBy = userContext.GetCurrentUserName()
                });
            }

            result.CreatedCustomerIds.Add(entity.Id);
            result.Created++;
        }

        await store.SaveChangesAsync(ct);
        await customers.AddLogAsync(null, "CsvImport",
            $"created={result.Created};dup={result.SkippedDuplicatePhone}", ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<(byte[] Bytes, string FileName)> ExportCsvAsync(CancellationToken ct = default)
    {
        var rows = await csv.ListExportRowsAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("Id,Tên,Số điện thoại,Ngày tạo,Thẻ,Kênh Zalo,Tên Zalo,Lần nhắn cuối");
        foreach (var c in rows)
        {
            sb.Append(Escape(c.Id.ToString())).Append(',')
                .Append(Escape(c.DisplayName)).Append(',')
                .Append(Escape(c.PhoneE164 ?? "")).Append(',')
                .Append(Escape(c.CreatedAt.ToString("o", CultureInfo.InvariantCulture))).Append(',')
                .Append(Escape(string.Join("; ", c.Tags))).Append(',')
                .Append(Escape(string.Join("; ", c.ZaloChannels))).Append(',')
                .Append(Escape(string.Join("; ", c.ZaloNames))).Append(',')
                .Append(Escape(c.LastMessageAt is null ? "" : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(c.LastMessageAt.Value, DateTimeKind.Utc), CrmVietnamTime.Zone).ToString("dd/MM/yyyy HH:mm")))
                .AppendLine();
        }

        await customers.AddLogAsync(null, "CsvExport", $"count={rows.Count}", ct);
        var body = Utf8Bom.GetBytes(sb.ToString());
        var preamble = Utf8Bom.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return (bytes, $"crm-customers-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    public byte[] GetCsvTemplateBytes()
    {
        var body = Utf8Bom.GetBytes("Tên,Số điện thoại,Ghi chú\r\n");
        var preamble = Utf8Bom.GetPreamble();
        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        return bytes;
    }

    public static void ValidateCsvLength(long length)
    {
        if (length <= 0 || length > 2 * 1024 * 1024)
            throw new InvalidOperationException("File CSV không hợp lệ hoặc quá lớn");
    }

    private async Task<List<CrmCsvPreviewRow>> ParseCsvRowsAsync(Stream content, long length, CancellationToken ct)
    {
        using var input = content;
        ValidateCsvLength(length);
        using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = await reader.ReadToEndAsync(ct);
        var records = ReadCsvRecords(text, preserveQuotedNewlines: true);
        if (records.Count < 2)
            throw new InvalidOperationException("CSV cần dòng tiêu đề và ít nhất một dòng dữ liệu");

        var header = records[0].Cells;
        var nameIdx = FindHeader(header, "tên", "ten", "name", "displayName", "họ tên");
        var phoneIdx = FindHeader(header, "số điện thoại", "so dien thoai", "phone", "phonee164", "sđt", "sdt");
        var noteIdx = FindHeader(header, "ghi chú", "ghi chu", "note", "notes");
        if (nameIdx < 0)
            throw new InvalidOperationException("CSV thiếu cột Tên");

        var existingPhones = await csv.ListExistingPhonesAsync(ct);
        var phoneMap = existingPhones
            .Where(x => !string.IsNullOrWhiteSpace(x.PhoneE164))
            .GroupBy(x => x.PhoneE164!)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);

        var rows = new List<CrmCsvPreviewRow>();
        var seenInFile = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < records.Count; i++)
        {
            var cells = records[i].Cells;
            var row = new CrmCsvPreviewRow { LineNumber = records[i].LineNumber };
            row.DisplayName = DecodeCsvIdentityCell(GetCell(cells, nameIdx));
            row.PhoneRaw = phoneIdx >= 0 ? DecodeCsvIdentityCell(GetCell(cells, phoneIdx)) : null;
            // Chỉ cắt khoảng trắng ngang; xuống dòng đầu/cuối trong ô có ngoặc kép là dữ liệu của ghi chú.
            row.Note = noteIdx >= 0 ? NormalizeCsvNewlines(GetCell(cells, noteIdx)).Trim(' ', '\t') : null;
            if (string.IsNullOrWhiteSpace(row.Note)) row.Note = null;

            if (string.IsNullOrWhiteSpace(row.DisplayName))
            {
                row.Status = "invalid";
                row.Message = "Thiếu tên";
                rows.Add(row);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(row.PhoneRaw))
            {
                var e164 = VietnamesePhoneNormalizer.TryNormalize(row.PhoneRaw);
                if (e164 is null)
                {
                    row.Status = "invalid";
                    row.Message = "Số điện thoại không hợp lệ";
                    rows.Add(row);
                    continue;
                }

                row.PhoneE164 = e164;
                if (!seenInFile.Add(e164))
                {
                    row.Status = "invalid";
                    row.Message = "Trùng số trong file";
                    rows.Add(row);
                    continue;
                }

                if (phoneMap.TryGetValue(e164, out var existingId))
                {
                    row.Status = "duplicate_phone";
                    row.ExistingCustomerId = existingId;
                    row.Message = "Số đã có — gợi ý gộp, không ghi đè";
                    rows.Add(row);
                    continue;
                }
            }

            row.Status = "create";
            rows.Add(row);
        }

        return rows;
    }

    private async Task EnsureCustomerAsync(Guid customerId, CancellationToken ct)
    {
        if (!await store.CustomerExistsAsync(customerId, ct))
            throw new KeyNotFoundException("Khách không tồn tại");
    }

    private static CrmCustomerNoteResponse ToNote(CrmCustomerNoteModel n) => new()
    {
        Id = n.Id,
        CrmCustomerId = n.CrmCustomerId,
        Body = n.Body,
        CrmOpportunityId = n.CrmOpportunityId,
        CreatedAt = n.CreatedAt,
        CreatedBy = n.CreatedBy,
        UpdatedAt = n.UpdatedAt
    };

    internal static DateTime ToVietnamLocal(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.SpecifyKind(utc, DateTimeKind.Utc), VietnamTz);

    internal static DateTime VietnamTodayStartUtc()
    {
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, VietnamTz);
        var startLocal = localNow.Date;
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified), VietnamTz);
    }

    private static int FindHeader(string[] header, params string[] aliases)
    {
        for (var i = 0; i < header.Length; i++)
        {
            var h = header[i].Trim().ToLowerInvariant();
            if (aliases.Any(a => h == a.ToLowerInvariant()))
                return i;
        }

        return -1;
    }

    /// <summary>Nhãn tiếng Việt cho thay đổi hồ sơ khách trên dòng thời gian.</summary>
    internal static string CustomerChangeTimelineTitle(string actionType) => actionType switch
    {
        "Create" => "Tạo khách",
        "Update" => "Cập nhật thông tin khách",
        "Merge" => "Gộp khách",
        "Split" => "Tách khách",
        "ConfirmPhone" => "Xác nhận số điện thoại",
        "SetPrimaryPhone" => "Đặt số chính",
        _ => actionType
    };

    /// <summary>Nhãn tiếng Việt cho thao tác bình luận trên dòng thời gian (không gồm MarkRead).</summary>
    internal static string CommentActionTimelineTitle(CommentActionType actionType) => actionType switch
    {
        CommentActionType.Reply => "Trả lời bình luận",
        CommentActionType.Hide => "Ẩn bình luận",
        CommentActionType.Unhide => "Hiện bình luận",
        CommentActionType.Delete => "Xoá bình luận",
        CommentActionType.ApprovePending => "Duyệt bình luận",
        CommentActionType.IgnorePending => "Bỏ qua bình luận chờ duyệt",
        CommentActionType.SetStatus => "Đổi trạng thái",
        CommentActionType.Assign => "Giao phụ trách",
        CommentActionType.AddNote => "Thêm ghi chú",
        _ => "Thao tác bình luận"
    };

    private static string GetCell(string[] cells, int idx)
        => idx >= 0 && idx < cells.Length ? cells[idx] : "";

    /// <summary>
    /// Đọc CSV theo bản ghi, không theo dòng vật lý: xuống dòng nằm trong ô có ngoặc kép thuộc về ô đó (bug c3476984).
    /// Dấu phân cách "," hoặc ";"; "" trong ngoặc kép là một dấu ". Xuống dòng chuẩn hoá thành \n, trừ khi <paramref name="preserveQuotedNewlines"/> là true: khi đó CR/CRLF trong ô có ngoặc kép được giữ nguyên. Bỏ bản ghi trống.
    /// LineNumber là dòng vật lý bắt đầu bản ghi.
    /// </summary>
    internal static List<(int LineNumber, string[] Cells)> ReadCsvRecords(string text, bool preserveQuotedNewlines = false)
    {
        var records = new List<(int, string[])>();
        var cells = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        var line = 1;
        var recordStart = 1;

        void EndRecord()
        {
            cells.Add(sb.ToString());
            sb.Clear();
            if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                records.Add((recordStart, cells.ToArray()));
            cells.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\r')
            {
                if (inQuotes && preserveQuotedNewlines)
                {
                    sb.Append('\r');
                    if (i + 1 < text.Length && text[i + 1] == '\n') sb.Append(text[++i]);
                    line++;
                    continue;
                }
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                c = '\n';
            }

            if (c == '"')
            {
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else inQuotes = !inQuotes;
            }
            else if (c == '\n')
            {
                line++;
                if (inQuotes) sb.Append('\n');
                else
                {
                    EndRecord();
                    recordStart = line;
                }
            }
            else if ((c == ',' || c == ';') && !inQuotes)
            {
                cells.Add(sb.ToString());
                sb.Clear();
            }
            else sb.Append(c);
        }

        // Ngoặc kép chưa đóng tới cuối tệp: bản ghi đó đã nuốt các dòng sau, không thể tách lại an toàn → từ chối
        // cả tệp (preview và commit cùng lỗi) thay vì nhập dữ liệu sai.
        if (inQuotes)
            throw new InvalidOperationException(
                $"CSV lỗi: ngoặc kép mở ở dòng {recordStart} chưa được đóng. Hãy sửa tệp rồi tải lại.");

        EndRecord();
        return records;
    }

    private static bool FormulaAfterQuotes(string value, int start)
    {
        while (start < value.Length && value[start] == '\'') start++;
        return start < value.Length && "=+-@\t\r".Contains(value[start]);
    }

    private static string UnescapeFormula(string value)
        => value.StartsWith("'") && FormulaAfterQuotes(value, 0) ? value[1..] : value;

    private static string NormalizeCsvNewlines(string value)
        => value.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string DecodeCsvIdentityCell(string value)
    {
        var escaped = value.StartsWith("'") && FormulaAfterQuotes(value, 0);
        var decoded = UnescapeFormula(value);
        return escaped ? decoded.TrimEnd() : NormalizeCsvNewlines(decoded).Trim();
    }

    private static string Escape(string value)
    {
        if (FormulaAfterQuotes(value, 0)) value = "'" + value;
        if (value.Contains('"') || value.Contains(',') || value.Contains(';') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
