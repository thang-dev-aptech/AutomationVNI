using Backend.Modules.SocialChannel.Enums;
using Backend.Data;
using Backend.Modules.Crm.Customers.Application;
using Backend.Modules.Crm.Customers.Domain;
using Backend.Shared;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm.Customers.Infrastructure;

internal sealed class EfCrmCustomerQueries(AppDbContext db) : ICrmCustomerQueries
{
    public async Task<PagedResult<CrmCustomerListItemResponse>> FilterAsync(
        CrmCustomerFilterRequest request, CancellationToken ct)
    {
        var query = db.CrmCustomers.AsNoTracking().Where(x => !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var kw = request.Keyword.Trim();
            var phoneNorm = VietnamesePhoneNormalizer.TryNormalize(kw);
            query = query.Where(x =>
                x.DisplayName.Contains(kw)
                || (x.PhoneE164 != null && x.PhoneE164.Contains(kw))
                || (phoneNorm != null && x.PhoneE164 == phoneNorm)
                || db.CrmCustomerPhoneSuggestions.Any(s => !s.IsDeleted && !s.IsDismissed
                    && s.CrmCustomerId == x.Id && (s.PhoneE164.Contains(kw) || (phoneNorm != null && s.PhoneE164 == phoneNorm)))
                || db.CrmCustomerIdentities.Any(i =>
                    !i.IsDeleted
                    && i.CrmCustomerId == x.Id
                    && (i.ExternalId.Contains(kw)
                        || (i.DisplayName != null && i.DisplayName.Contains(kw)))));
        }

        if (!string.IsNullOrWhiteSpace(request.PhoneE164))
        {
            var phone = VietnamesePhoneNormalizer.TryNormalize(request.PhoneE164)
                        ?? request.PhoneE164.Trim();
            query = query.Where(x => x.PhoneE164 == phone || db.CrmCustomerPhoneSuggestions.Any(s =>
                !s.IsDeleted && !s.IsDismissed && s.CrmCustomerId == x.Id && s.PhoneE164 == phone));
        }

        if (request.HasPhone == true)
            query = query.Where(x => (x.PhoneE164 != null && x.PhoneE164 != "")
                || db.CrmCustomerPhoneSuggestions.Any(s => !s.IsDeleted && !s.IsDismissed && s.CrmCustomerId == x.Id));
        else if (request.HasPhone == false)
            query = query.Where(x => (x.PhoneE164 == null || x.PhoneE164 == "")
                && !db.CrmCustomerPhoneSuggestions.Any(s => !s.IsDeleted && !s.IsDismissed && s.CrmCustomerId == x.Id));

        var total = await query.CountAsync(ct);
        var index = Math.Max(1, request.Index);
        var size = Math.Clamp(request.Size, 1, 100);
        var page = await query
            .OrderByDescending(x => x.UpdatedAt ?? x.CreatedAt)
            .Skip((index - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        var ids = page.Select(x => x.Id).ToList();
        var counts = await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && ids.Contains(x.CrmCustomerId))
            .GroupBy(x => x.CrmCustomerId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var activity = await LoadListActivityAsync(ids, ct);

        return new PagedResult<CrmCustomerListItemResponse>
        {
            Items = page.Select(x =>
            {
                var (lastInteractionAt, assignedTo) = activity.GetValueOrDefault(x.Id);
                return new CrmCustomerListItemResponse
                {
                    Id = x.Id,
                    DisplayName = x.DisplayName,
                    PhoneE164 = x.PhoneE164,
                    IdentityCount = counts.GetValueOrDefault(x.Id),
                    LastInteractionAt = lastInteractionAt,
                    AssignedTo = assignedTo,
                    CreatedAt = x.CreatedAt,
                    UpdatedAt = x.UpdatedAt
                };
            }).ToList(),
            Total = total,
            Index = index,
            Size = size
        };
    }

    /// <summary>
    /// Một truy vấn hội thoại và một truy vấn bình luận cho đúng trang khách.
    /// LastInteractionAt = max(LastMessageAt, CommentedAt) qua danh tính chưa xoá,
    /// khớp Platform (của kênh) + SocialChannelId + ExternalId. AssignedTo lấy từ
    /// hội thoại có LastMessageAt mới nhất, không lấy từ bình luận.
    /// </summary>
    private async Task<Dictionary<Guid, (DateTime? LastInteractionAt, string? AssignedTo)>> LoadListActivityAsync(
        List<Guid> ids, CancellationToken ct)
    {
        var result = ids.ToDictionary(id => id, _ => ((DateTime?)null, (string?)null));
        if (ids.Count == 0) return result;

        var conversations = await (
            from i in db.CrmCustomerIdentities.AsNoTracking()
            join ch in db.SocialChannels.AsNoTracking() on i.SocialChannelId equals ch.Id
            join c in db.PageConversations.AsNoTracking() on i.SocialChannelId equals c.SocialChannelId
            where ids.Contains(i.CrmCustomerId)
                && !i.IsDeleted
                && !ch.IsDeleted
                && !c.IsDeleted
                && i.Platform == ch.Platform
                && c.ParticipantExternalId != null
                && i.ExternalId == c.ParticipantExternalId.Trim()
            select new { i.CrmCustomerId, c.LastMessageAt, c.AssignedTo }
        ).ToListAsync(ct);

        var comments = await (
            from i in db.CrmCustomerIdentities.AsNoTracking()
            join ch in db.SocialChannels.AsNoTracking() on i.SocialChannelId equals ch.Id
            join c in db.SocialComments.AsNoTracking() on i.SocialChannelId equals c.SocialChannelId
            where ids.Contains(i.CrmCustomerId)
                && !i.IsDeleted
                && !ch.IsDeleted
                && !c.IsDeleted
                && c.AuthorExternalId != null
                && i.Platform == ch.Platform
                && i.Platform == c.Platform
                && i.ExternalId == c.AuthorExternalId.Trim()
            select new { i.CrmCustomerId, c.CommentedAt }
        ).ToListAsync(ct);

        foreach (var id in ids)
        {
            var newest = conversations
                .Where(x => x.CrmCustomerId == id && x.LastMessageAt.HasValue)
                .OrderByDescending(x => x.LastMessageAt)
                .ThenBy(x => x.AssignedTo)
                .FirstOrDefault();
            DateTime? last = newest?.LastMessageAt;
            DateTime? commentLast = comments
                .Where(x => x.CrmCustomerId == id && x.CommentedAt.HasValue)
                .Select(x => x.CommentedAt)
                .DefaultIfEmpty(null)
                .Max();
            if (commentLast.HasValue && (!last.HasValue || commentLast > last))
                last = commentLast;
            result[id] = (last, newest?.AssignedTo);
        }

        return result;
    }

    public async Task<CrmCustomerDetailResponse?> GetAsync(Guid id, CancellationToken ct)
    {
        var customer = await db.CrmCustomers.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (customer is null) return null;

        var identities = await db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == id)
            .ToListAsync(ct);
        var channelIds = identities.Select(x => x.SocialChannelId).Distinct().ToList();
        var channels = await db.SocialChannels.AsNoTracking()
            .Where(x => channelIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.PageName, ct);

        var suggestions = await db.CrmCustomerPhoneSuggestions.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == id && !x.IsDismissed)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(ct);

        var tagIds = await db.CrmCustomerTagLinks.AsNoTracking()
            .Where(x => !x.IsDeleted && x.CrmCustomerId == id)
            .Select(x => x.CrmTagId)
            .ToListAsync(ct);

        var noteCount = await db.CrmCustomerNotes.CountAsync(x => !x.IsDeleted && x.CrmCustomerId == id, ct);
        var reminderCount = await db.CrmCustomerReminders.CountAsync(
            x => !x.IsDeleted && x.CrmCustomerId == id, ct);

        return new CrmCustomerDetailResponse
        {
            Id = customer.Id,
            DisplayName = customer.DisplayName,
            PhoneE164 = customer.PhoneE164,
            CreatedAt = customer.CreatedAt,
            UpdatedAt = customer.UpdatedAt,
            Identities = identities.Select(i => new CrmCustomerIdentityResponse
            {
                Id = i.Id,
                CrmCustomerId = i.CrmCustomerId,
                Platform = i.Platform,
                SocialChannelId = i.SocialChannelId,
                ChannelName = channels.GetValueOrDefault(i.SocialChannelId),
                ExternalId = i.ExternalId,
                Source = i.Source,
                DisplayName = i.DisplayName,
                AvatarUrl = i.AvatarUrl
            }).ToList(),
            PhoneSuggestions = suggestions.Select(s => new CrmCustomerPhoneSuggestionResponse
            {
                Id = s.Id,
                PhoneE164 = s.PhoneE164,
                RawMatched = s.RawMatched,
                SourceMessageId = s.SourceMessageId,
                SourceCommentId = s.SourceCommentId
            }).ToList(),
            TagIds = tagIds,
            NoteCount = noteCount,
            ReminderCount = reminderCount
        };
    }

    public async Task<List<CustomerMergeCandidate>> ListMergeCandidatesAsync(CancellationToken ct)
    {
        var customers = await db.CrmCustomers.AsNoTracking().Where(x => !x.IsDeleted)
            .Select(x => new CustomerMergeCandidate(x.Id, x.DisplayName, x.PhoneE164)).ToListAsync(ct);
        var customerIds = customers.Select(x => x.Id).ToList();
        var otherPhones = await db.CrmCustomerPhoneSuggestions.AsNoTracking()
            .Where(x => !x.IsDeleted && !x.IsDismissed && customerIds.Contains(x.CrmCustomerId))
            .Select(x => new { x.CrmCustomerId, x.PhoneE164 }).ToListAsync(ct);
        var byCustomer = customers.ToDictionary(x => x.Id);
        customers.AddRange(otherPhones.Select(x => new CustomerMergeCandidate(
            x.CrmCustomerId, byCustomer[x.CrmCustomerId].DisplayName, x.PhoneE164)));
        return customers;
    }

    public Task<List<CustomerMergeIdentity>> ListMergeIdentitiesAsync(CancellationToken ct)
        => db.CrmCustomerIdentities.AsNoTracking()
            .Where(x => !x.IsDeleted)
            .Select(x => new CustomerMergeIdentity(x.Platform, x.ExternalId, x.SocialChannelId, x.CrmCustomerId))
            .ToListAsync(ct);

    public async Task<(int Customers, int Identities)> CountActiveAsync(CancellationToken ct)
    {
        var customers = await db.CrmCustomers.CountAsync(x => !x.IsDeleted, ct);
        var identities = await db.CrmCustomerIdentities.CountAsync(x => !x.IsDeleted, ct);
        return (customers, identities);
    }

    public Task<List<Guid>> ListBackfillConversationsAsync(CancellationToken ct)
        => db.PageConversations.AsNoTracking()
            .Where(x => !x.IsDeleted && x.ParticipantExternalId != ""
                && x.ConversationKind == Backend.Modules.PageMessage.Domain.ZaloOa.ZaloConversationKind.Direct)
            .Join(db.SocialChannels.AsNoTracking(), conversation => conversation.SocialChannelId, channel => channel.Id, (conversation, channel) => new { conversation, channel.ChannelType })
            // Chat Zalo cá nhân chỉ mới có tên trong danh sách, chưa có tin nào, thì chưa phải khách.
            .Where(x => x.ChannelType != SocialChannelType.ZaloPersonal || x.conversation.LastMessageAt != null)
            .Select(x => x.conversation.Id)
            .ToListAsync(ct);

    public async Task<List<CustomerBackfillComment>> ListBackfillCommentsAsync(CancellationToken ct)
    {
        // Distinct trên anonymous type như bản gốc để SQL không đổi; map sang record sau khi đọc.
        var rows = await db.SocialComments.AsNoTracking()
            .Where(x => !x.IsDeleted
                        && !x.IsFromPage
                        && x.AuthorExternalId != null
                        && x.AuthorExternalId != "")
            .Select(x => new
            {
                x.Platform,
                x.SocialChannelId,
                x.AuthorExternalId,
                x.AuthorName
            })
            .Distinct()
            .ToListAsync(ct);
        return rows.Select(x => new CustomerBackfillComment(x.Platform, x.SocialChannelId, x.AuthorExternalId!, x.AuthorName))
            .ToList();
    }
}
