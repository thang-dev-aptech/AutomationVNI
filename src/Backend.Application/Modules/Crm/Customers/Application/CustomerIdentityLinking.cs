using Backend.Modules.Crm.Customers.Domain;
using Backend.Modules.SocialChannel.Enums;

namespace Backend.Modules.Crm.Customers.Application;

public interface ICustomerIdentityStore
{
    Task<CrmCustomerIdentityModel?> FindIdentityAsync(SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct);
    /// <summary>Gắn mã vào khách nếu mã chưa thuộc ai, rồi trả khách đang giữ mã. Không làm hỏng giao dịch đang mở khi trùng.</summary>
    Task<Guid?> ClaimIdentityAsync(Guid customerId, SocialPlatform platform, Guid socialChannelId, string externalId, CancellationToken ct);
    Task<CrmCustomerModel?> FindCustomerAsync(Guid id, CancellationToken ct);
    Task<bool> CustomerExistsAsync(Guid id, CancellationToken ct);
    /// <summary>Atomically stores new message/comment phones as primary or active other phones.</summary>
    Task SaveDetectedPhonesAsync(Guid customerId, IReadOnlyList<(string E164, string RawMatched)> phones,
        Guid? sourceMessageId, Guid? sourceCommentId, CancellationToken ct, bool onlyIfNoRow = false);
    /// <summary>
    /// Giữ hội thoại và kênh của nó trong một giao dịch, đọc lại rồi chạy <paramref name="work"/>.
    /// <c>false</c>, không ghi gì: hội thoại đã xoá, hoặc khách của nó bị xoá giữa chừng.
    /// </summary>
    Task<bool> HoldConversationAsync(Guid conversationId, Func<CustomerBackfillConversation, Task> work, CancellationToken ct);
    void AddCustomer(CrmCustomerModel customer);
    void AddIdentity(CrmCustomerIdentityModel identity);
    void AddSuggestion(CrmCustomerPhoneSuggestionModel suggestion);
    Task SaveChangesAsync(CancellationToken ct);
}

public class CustomerIdentityLinking(ICustomerIdentityStore store)
{
    public async Task<Guid> EnsureLinkedAsync(SocialPlatform platform, Guid socialChannelId, string externalId, string? displayName, CrmIdentitySource source, string? avatarUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(externalId))
            throw new ArgumentException("ExternalId bắt buộc", nameof(externalId));

        var ext = externalId.Trim();
        var existing = await store.FindIdentityAsync(platform, socialChannelId, ext, ct);
        if (existing is not null)
        {
            var touched = false;
            if (!string.IsNullOrWhiteSpace(displayName)
                && !string.Equals(existing.DisplayName, displayName, StringComparison.Ordinal))
            {
                existing.DisplayName = displayName.Trim();
                touched = true;
            }

            if (!string.IsNullOrWhiteSpace(avatarUrl) && existing.AvatarUrl != avatarUrl)
            {
                existing.AvatarUrl = avatarUrl;
                touched = true;
            }

            existing.Source = source;
            if (touched)
            {
                existing.UpdatedAt = DateTime.UtcNow;
                var customer = await store.FindCustomerAsync(existing.CrmCustomerId, ct);
                if (customer is not null
                    && !string.IsNullOrWhiteSpace(displayName)
                    && customer.DisplayName == existing.ExternalId)
                {
                    customer.DisplayName = displayName.Trim();
                    customer.UpdatedAt = DateTime.UtcNow;
                }
            }

            await store.SaveChangesAsync(ct);
            return existing.CrmCustomerId;
        }

        var name = string.IsNullOrWhiteSpace(displayName) ? ext : displayName.Trim();
        var customerEntity = new CrmCustomerModel
        {
            Id = Guid.NewGuid(),
            DisplayName = name,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "system:identity-link"
        };
        store.AddCustomer(customerEntity);
        store.AddIdentity(new CrmCustomerIdentityModel
        {
            Id = Guid.NewGuid(),
            CrmCustomerId = customerEntity.Id,
            Platform = platform,
            SocialChannelId = socialChannelId,
            ExternalId = ext,
            Source = source,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            AvatarUrl = avatarUrl,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = "system:identity-link"
        });
        await store.SaveChangesAsync(ct);
        return customerEntity.Id;
    }

    /// <summary>Gắn mã vào đúng khách cho trước. <c>false</c>: mã đang thuộc khách khác, không đổi gì.</summary>
    public async Task<bool> AttachAsync(Guid customerId, SocialPlatform platform, Guid channelId, string externalId, CancellationToken ct)
        => await store.ClaimIdentityAsync(customerId, platform, channelId, externalId, ct) == customerId;

    public async Task SuggestPhonesFromTextAsync(Guid customerId, string? text, Guid? sourceMessageId, Guid? sourceCommentId, CancellationToken ct)
    {
        // CrmCustomerPhoneSuggestion rows that remain open now represent confirmed "other phones".
        await store.SaveDetectedPhonesAsync(customerId, VietnamesePhoneNormalizer.ExtractFromText(text), sourceMessageId, sourceCommentId, ct);
    }

    public async Task SuggestPhonesFromMessageAsync(Guid customerId, string? text, Guid messageId, CancellationToken ct)
    {
        await store.SaveDetectedPhonesAsync(customerId, VietnamesePhoneNormalizer.ExtractFromText(text), messageId, null, ct);
    }

    /// <summary>
    /// Trích lại khi webhook phát lại tin/bình luận cũ: chỉ lưu số CHƯA từng có hàng nào của khách
    /// (kể cả đã xoá, đã ẩn, nhân viên đã xoá hoặc đã thay), nên không làm số cũ quay lại.
    /// </summary>
    public async Task SuggestMissingPhonesFromTextAsync(Guid customerId, string? text, Guid? sourceMessageId, Guid? sourceCommentId, CancellationToken ct)
    {
        await store.SaveDetectedPhonesAsync(customerId, VietnamesePhoneNormalizer.ExtractFromText(text), sourceMessageId, sourceCommentId, ct, onlyIfNoRow: true);
    }
}
