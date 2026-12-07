using System.Globalization;
using System.Text;
using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Opportunities;
using Backend.Modules.Crm.Opportunities.Application;
using Backend.Modules.PageMessage;
using Backend.Modules.SocialComment;
using Backend.Modules.SocialComment.Enums;
using Backend.Shared;
using Backend.Shared.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers;

/// <summary>Timeline, ghi chú, tạo tay, CSV, xoá — phần care của CRM-CUSTOMER-01.</summary>
public class CrmCustomerCareService(
    AppDbContext db,
    IUserContext userContext,
    CrmCustomerService customers,
    ICrmOpportunityLinks opportunityLinks)
{
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);
    private static readonly TimeZoneInfo VietnamTz = ResolveVietnamTz();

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
            var dup = await db.CrmCustomers.AnyAsync(x => !x.IsDeleted && x.PhoneE164 == phone, ct);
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
        db.CrmCustomers.Add(entity);
        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(entity.Id, "Create", name, ct);
        return (await customers.GetAsync(entity.Id, ct))!;
    }

    public async Task<CrmCustomerDetailResponse?> UpdateAsync(
        Guid id, UpdateCrmCustomerRequest request, CancellationToken ct = default)
    {
        var entity = await db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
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
                var dup = await db.CrmCustomers.AnyAsync(x =>
                    !x.IsDeleted && x.PhoneE164 == phone && x.Id != id, ct);
                if (dup)
                    throw new InvalidOperationException("Số điện thoại đã thuộc khách khác");
            }
        }

        entity.DisplayName = name;
        entity.PhoneE164 = phone;
        entity.UpdatedAt = DateTime.UtcNow;
        entity.UpdatedBy = userContext.GetCurrentUserName();
        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(id, "Update", $"{name}|{phone}", ct);
        return await customers.GetAsync(id, ct);
    }

    /// <summary>
    /// Xoá mềm khách cùng mọi cơ hội chưa xoá của khách, người theo dõi các cơ hội đó và identity của khách, trong một transaction
    /// (quyết định PCS: cơ hội không được sống lâu hơn khách). Audit chỉ ghi ID và số lượng.
    /// </summary>
    public async Task SoftDeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entity = await db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct)
                     ?? throw new KeyNotFoundException("Khách không tồn tại");
        var now = DateTime.UtcNow;
        var actor = userContext.GetCurrentUserName();
        entity.IsDeleted = true;
        entity.DeletedAt = now;
        entity.DeletedBy = actor;
        entity.UpdatedAt = now;

        var opportunityIds = await db.CrmOpportunities
            .Where(x => x.CrmCustomerId == id && !x.IsDeleted)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var watchers = 0;
        if (opportunityIds.Count > 0)
        {
            watchers = await db.CrmOpportunityWatchers
                .Where(x => opportunityIds.Contains(x.OpportunityId) && !x.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.IsDeleted, true)
                    .SetProperty(x => x.DeletedAt, now)
                    .SetProperty(x => x.DeletedBy, actor), ct);
            await db.CrmOpportunities
                .Where(x => opportunityIds.Contains(x.Id) && x.CrmCustomerId == id && !x.IsDeleted)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.IsDeleted, true)
                    .SetProperty(x => x.DeletedAt, now)
                    .SetProperty(x => x.DeletedBy, actor)
                    .SetProperty(x => x.UpdatedAt, now), ct);
        }

        // Identity của khách đã xoá không được tiếp tục liên kết tin nhắn/bình luận mới về khách này: xoá mềm để
        // EnsureLinkedAsync tạo khách mới cho người đó (unique index identity lọc IsDeleted = 0).
        var identities = await db.CrmCustomerIdentities
            .Where(x => x.CrmCustomerId == id && !x.IsDeleted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsDeleted, true)
                .SetProperty(x => x.DeletedAt, now)
                .SetProperty(x => x.DeletedBy, actor), ct);

        customers.StageLog(id, "SoftDelete", DeletePayload(id, opportunityIds, watchers, identities));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Xoá hẳn khách cùng dữ liệu CRM của khách, mọi cơ hội của khách (kể cả đã xoá mềm) và người theo dõi các cơ
    /// hội đó. Chỉ đụng bản ghi thuộc đúng khách này.
    /// </summary>
    public async Task HardDeleteAsync(Guid id, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entity = await db.CrmCustomers.FirstOrDefaultAsync(x => x.Id == id, ct)
                     ?? throw new KeyNotFoundException("Khách không tồn tại");

        var opportunityIds = await db.CrmOpportunities
            .Where(x => x.CrmCustomerId == id)
            .Select(x => x.Id)
            .ToListAsync(ct);
        var watchers = 0;
        if (opportunityIds.Count > 0)
        {
            watchers = await db.CrmOpportunityWatchers
                .Where(x => opportunityIds.Contains(x.OpportunityId))
                .ExecuteDeleteAsync(ct);
            await db.CrmOpportunities
                .Where(x => opportunityIds.Contains(x.Id) && x.CrmCustomerId == id)
                .ExecuteDeleteAsync(ct);
        }

        var identities = await db.CrmCustomerIdentities.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerNotes.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerReminders.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerTagLinks.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerPhoneSuggestions.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerActionLogs.Where(x => x.CrmCustomerId == id).ExecuteDeleteAsync(ct);
        await db.CrmCustomerMergeRecords
            .Where(x => x.KeptCustomerId == id || x.MergedCustomerId == id)
            .ExecuteDeleteAsync(ct);
        db.CrmCustomers.Remove(entity);
        // Log sau khi xoá khách: gắn CrmCustomerId = null, payload chỉ giữ ID và số lượng.
        customers.StageLog(null, "HardDelete", DeletePayload(id, opportunityIds, watchers, identities));
        await db.SaveChangesAsync(ct);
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
        return await db.CrmCustomerNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new CrmCustomerNoteResponse
            {
                Id = x.Id,
                CrmCustomerId = x.CrmCustomerId,
                Body = x.Body,
                CrmOpportunityId = x.CrmOpportunityId,
                CreatedAt = x.CreatedAt,
                CreatedBy = x.CreatedBy,
                UpdatedAt = x.UpdatedAt
            })
            .ToListAsync(ct);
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
        db.CrmCustomerNotes.Add(note);
        await opportunityLinks.TouchActivityAsync(note.CrmOpportunityId, ct);
        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "AddNote", note.Id.ToString(), ct);
        return ToNote(note);
    }

    public async Task<CrmCustomerNoteResponse?> UpdateNoteAsync(
        Guid customerId, Guid noteId, UpdateCrmCustomerNoteRequest request, CancellationToken ct = default)
    {
        var note = await db.CrmCustomerNotes.FirstOrDefaultAsync(x =>
            x.Id == noteId && x.CrmCustomerId == customerId && !x.IsDeleted, ct);
        if (note is null) return null;
        var body = (request.Body ?? "").Trim();
        if (string.IsNullOrWhiteSpace(body))
            throw new InvalidOperationException("Nội dung ghi chú bắt buộc");
        note.Body = body;
        note.UpdatedAt = DateTime.UtcNow;
        note.UpdatedBy = userContext.GetCurrentUserName();
        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "UpdateNote", noteId.ToString(), ct);
        return ToNote(note);
    }

    public async Task SoftDeleteNoteAsync(Guid customerId, Guid noteId, CancellationToken ct = default)
    {
        var note = await db.CrmCustomerNotes.FirstOrDefaultAsync(x =>
            x.Id == noteId && x.CrmCustomerId == customerId && !x.IsDeleted, ct)
            ?? throw new KeyNotFoundException("Ghi chú không tồn tại");
        note.IsDeleted = true;
        note.DeletedAt = DateTime.UtcNow;
        note.DeletedBy = userContext.GetCurrentUserName();
        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(customerId, "DeleteNote", noteId.ToString(), ct);
    }

    public async Task<IReadOnlyList<CrmTimelineItemResponse>> GetTimelineAsync(
        Guid customerId, CancellationToken ct = default)
    {
        await EnsureCustomerAsync(customerId, ct);
        var identities = await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .ToListAsync(ct);

        var items = new List<CrmTimelineItemResponse>();
        var channelIds = identities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channelNames = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

        foreach (var idn in identities)
        {
            var conversations = await db.PageConversations.AsNoTracking()
                .Where(x => !x.IsDeleted
                            && x.SocialChannelId == idn.SocialChannelId
                            && x.ParticipantExternalId == idn.ExternalId)
                .Select(x => x.Id)
                .ToListAsync(ct);

            if (conversations.Count > 0)
            {
                var messages = await db.PageMessages.AsNoTracking()
                    .Where(x => !x.IsDeleted && conversations.Contains(x.PageConversationId))
                    .Select(x => new { x.Id, x.Text, x.SentAt, x.CreatedAt, x.IsFromPage, x.SocialChannelId })
                    .ToListAsync(ct);
                foreach (var m in messages)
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

                var msgLogs = await db.MessageActionLogs.AsNoTracking()
                    .Where(x => !x.IsDeleted && conversations.Contains(x.PageConversationId)
                                && (x.ActionType == MessageActionType.Assign
                                    || x.ActionType == MessageActionType.SetStatus))
                    .Select(x => new { x.Id, x.ActionType, x.PayloadJson, x.ActorUserName, x.CreatedAt })
                    .ToListAsync(ct);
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

            var comments = await db.SocialComments.AsNoTracking()
                .Where(x => !x.IsDeleted
                            && x.SocialChannelId == idn.SocialChannelId
                            && x.AuthorExternalId == idn.ExternalId)
                .Select(x => new
                {
                    x.Id, x.Message, x.CommentedAt, x.CreatedAt, x.InboxStatus,
                    x.AssignedTo, x.SocialChannelId
                })
                .ToListAsync(ct);
            foreach (var c in comments)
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
                var cLogs = await db.CommentActionLogs.AsNoTracking()
                    .Where(x => !x.IsDeleted
                                && commentIds.Contains(x.SocialCommentId)
                                && x.ActionType != CommentActionType.MarkRead)
                    .Select(x => new { x.Id, x.ActionType, x.ActorUserName, x.PayloadJson, x.CreatedAt })
                    .ToListAsync(ct);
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

        var notes = await db.CrmCustomerNotes.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId)
            .Select(x => new { x.Id, x.Body, x.CreatedAt, x.CreatedBy })
            .ToListAsync(ct);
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

        var custLogs = await db.CrmCustomerActionLogs.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == customerId
                        && (x.ActionType == "Merge" || x.ActionType == "Split"
                            || x.ActionType == "Update" || x.ActionType == "ConfirmPhone"
                            || x.ActionType == "Create"))
            .Select(x => new { x.Id, x.ActionType, x.ActorUserName, x.PayloadJson, x.CreatedAt })
            .ToListAsync(ct);
        foreach (var log in custLogs)
        {
            items.Add(new CrmTimelineItemResponse
            {
                Kind = "customer-change",
                At = log.CreatedAt,
                Title = log.ActionType,
                Body = log.PayloadJson,
                RefId = log.Id,
                Actor = log.ActorUserName
            });
        }

        return items.OrderByDescending(x => x.At).ToList();
    }

    public async Task<CrmCsvPreviewResponse> PreviewCsvAsync(IFormFile file, CancellationToken ct = default)
    {
        var rows = await ParseCsvRowsAsync(file, ct);
        return new CrmCsvPreviewResponse
        {
            TotalRows = rows.Count,
            CreateCount = rows.Count(r => r.Status == "create"),
            DuplicatePhoneCount = rows.Count(r => r.Status == "duplicate_phone"),
            InvalidCount = rows.Count(r => r.Status == "invalid"),
            Rows = rows
        };
    }

    public async Task<CrmCsvCommitResponse> CommitCsvAsync(IFormFile file, CancellationToken ct = default)
    {
        var rows = await ParseCsvRowsAsync(file, ct);
        var result = new CrmCsvCommitResponse
        {
            Invalid = rows.Count(r => r.Status == "invalid"),
            SkippedDuplicatePhone = rows.Count(r => r.Status == "duplicate_phone")
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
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
            db.CrmCustomers.Add(entity);
            if (!string.IsNullOrWhiteSpace(row.Note))
            {
                db.CrmCustomerNotes.Add(new CrmCustomerNoteModel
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

        await db.SaveChangesAsync(ct);
        await customers.AddLogAsync(null, "CsvImport",
            $"created={result.Created};dup={result.SkippedDuplicatePhone}", ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<(byte[] Bytes, string FileName)> ExportCsvAsync(CancellationToken ct = default)
    {
        var rows = await db.CrmCustomers.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .OrderBy(x => x.DisplayName)
            .Select(x => new { x.Id, x.DisplayName, x.PhoneE164, x.CreatedAt })
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("Id,Tên,Số điện thoại,Ngày tạo");
        foreach (var c in rows)
        {
            sb.Append(Escape(c.Id.ToString())).Append(',')
                .Append(Escape(c.DisplayName)).Append(',')
                .Append(Escape(c.PhoneE164 ?? "")).Append(',')
                .Append(Escape(c.CreatedAt.ToString("o", CultureInfo.InvariantCulture)))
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

    private async Task<List<CrmCsvPreviewRow>> ParseCsvRowsAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length <= 0 || file.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("File CSV không hợp lệ hoặc quá lớn");

        using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await reader.ReadToEndAsync(ct);
        var records = ReadCsvRecords(text);
        if (records.Count < 2)
            throw new InvalidOperationException("CSV cần dòng tiêu đề và ít nhất một dòng dữ liệu");

        var header = records[0].Cells;
        var nameIdx = FindHeader(header, "tên", "ten", "name", "displayName", "họ tên");
        var phoneIdx = FindHeader(header, "số điện thoại", "so dien thoai", "phone", "phonee164", "sđt", "sdt");
        var noteIdx = FindHeader(header, "ghi chú", "ghi chu", "note", "notes");
        if (nameIdx < 0)
            throw new InvalidOperationException("CSV thiếu cột Tên");

        var existingPhones = await db.CrmCustomers.AsNoTracking()
            .Where(x => !x.IsDeleted && x.PhoneE164 != null)
            .Select(x => new { x.Id, x.PhoneE164 })
            .ToListAsync(ct);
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
            row.DisplayName = GetCell(cells, nameIdx).Trim();
            row.PhoneRaw = phoneIdx >= 0 ? GetCell(cells, phoneIdx).Trim() : null;
            // Chỉ cắt khoảng trắng ngang; xuống dòng đầu/cuối trong ô có ngoặc kép là dữ liệu của ghi chú.
            row.Note = noteIdx >= 0 ? GetCell(cells, noteIdx).Trim(' ', '\t') : null;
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
        if (!await db.CrmCustomers.AnyAsync(x => x.Id == customerId && !x.IsDeleted, ct))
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

    private static TimeZoneInfo ResolveVietnamTz()
    {
        foreach (var id in new[] { "Asia/Ho_Chi_Minh", "SE Asia Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }

        return TimeZoneInfo.CreateCustomTimeZone("VN", TimeSpan.FromHours(7), "VN", "VN");
    }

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
    /// Dấu phân cách "," hoặc ";"; "" trong ngoặc kép là một dấu ". Xuống dòng chuẩn hoá thành \n. Bỏ bản ghi trống.
    /// LineNumber là dòng vật lý bắt đầu bản ghi.
    /// </summary>
    internal static List<(int LineNumber, string[] Cells)> ReadCsvRecords(string text)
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

    private static string Escape(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }
}
