using System.Text.RegularExpressions;
using Backend.Shared.Repositories;

namespace Backend.Modules.Crm.QuickReplies.Application;

public sealed record CrmQuickReplyRequest(string? Title, string? Shortcut, string? Content, int? SortOrder);

public sealed record CrmQuickReplyResponse(Guid Id, string Title, string Shortcut, string Content, int SortOrder)
{
    public static CrmQuickReplyResponse From(CrmQuickReply reply)
        => new(reply.Id, reply.Title, reply.Shortcut, reply.Content, reply.SortOrder);
}

public sealed partial class CrmQuickReplyService(ICrmQuickReplyStore store, IUserContext userContext)
{
    [GeneratedRegex(@"\A[a-zA-Z0-9_-]+\z")]
    private static partial Regex ShortcutPattern();

    public Task<List<CrmQuickReplyResponse>> ListAsync(CancellationToken ct) => store.ListAsync(ct);

    public async Task<CrmQuickReplyResponse> CreateAsync(CrmQuickReplyRequest request, CancellationToken ct)
    {
        var reply = new CrmQuickReply
        {
            Id = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userContext.GetCurrentUserName(),
        };
        ApplyRequest(reply, request);
        store.Add(reply);
        await store.SaveAsync(ct);
        return CrmQuickReplyResponse.From(reply);
    }

    public async Task<CrmQuickReplyResponse> UpdateAsync(Guid id, CrmQuickReplyRequest request, CancellationToken ct)
    {
        var reply = await RequireActiveAsync(id, ct);
        ApplyRequest(reply, request);
        reply.UpdatedAt = DateTime.UtcNow;
        reply.UpdatedBy = userContext.GetCurrentUserName();
        await store.SaveAsync(ct);
        return CrmQuickReplyResponse.From(reply);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var reply = await RequireActiveAsync(id, ct);
        reply.IsDeleted = true;
        reply.DeletedAt = DateTime.UtcNow;
        reply.DeletedBy = userContext.GetCurrentUserName();
        await store.SaveAsync(ct);
    }

    public async Task ReorderAsync(IReadOnlyList<Guid>? ids, CancellationToken ct)
    {
        if (ids is null || ids.Distinct().Count() != ids.Count)
            throw new InvalidOperationException("Thứ tự phải chứa mỗi mẫu tin nhắn nhanh đúng một lần.");

        var replies = (await store.LoadActiveAsync(ct)).ToDictionary(reply => reply.Id);
        if (replies.Count != ids.Count || ids.Any(id => !replies.ContainsKey(id)))
            throw new InvalidOperationException("Danh sách mẫu đã thay đổi. Hãy tải lại trước khi sắp xếp.");

        var now = DateTime.UtcNow;
        var userName = userContext.GetCurrentUserName();
        for (var i = 0; i < ids.Count; i++)
        {
            var reply = replies[ids[i]];
            if (reply.SortOrder == i) continue;
            reply.SortOrder = i;
            reply.UpdatedAt = now;
            reply.UpdatedBy = userName;
        }

        await store.SaveAsync(ct);
    }

    private async Task<CrmQuickReply> RequireActiveAsync(Guid id, CancellationToken ct)
        => await store.FindActiveAsync(id, ct) ?? throw new KeyNotFoundException("Mẫu tin nhắn nhanh không tồn tại.");

    private static void ApplyRequest(CrmQuickReply reply, CrmQuickReplyRequest request)
    {
        var title = RequireText(request.Title, "Tiêu đề", CrmQuickReply.TitleLimit);
        var shortcut = RequireText(request.Shortcut, "Phím tắt", CrmQuickReply.ShortcutLimit);
        var content = RequireText(request.Content, "Nội dung", CrmQuickReply.ContentLimit);
        if (!ShortcutPattern().IsMatch(shortcut))
            throw new InvalidOperationException("Phím tắt chỉ được chứa chữ cái A–Z, chữ số, dấu gạch ngang và dấu gạch dưới.");

        reply.Title = title.Trim();
        reply.Shortcut = shortcut;
        reply.Content = content;
        reply.SortOrder = request.SortOrder ?? reply.SortOrder;
    }

    private static string RequireText(string? value, string label, int limit)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{label} là bắt buộc.");
        if (value.Length > limit)
            throw new InvalidOperationException($"{label} không được vượt quá {limit} ký tự.");
        return value;
    }
}
