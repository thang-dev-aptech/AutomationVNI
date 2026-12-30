namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

public sealed record ZaloCampaignCrmTag(Guid Id, string Name);

/// <summary>Chat 1-1 mang một thẻ, ở chính hội thoại hoặc ở khách của nó.</summary>
public sealed record ZaloCampaignTaggedChat(Guid TagId, Guid ConversationId);

public sealed record ZaloCampaignCrmCustomer(Guid Id, string Name);

/// <summary>
/// Phần dữ liệu CRM mà chiến dịch cần. Cài đặt ở module Crm, dùng cùng DbContext của scope nên chung giao dịch và khoá.
/// Mỗi hàm dùng số truy vấn cố định, không theo số người nhận.
/// </summary>
public interface IZaloCampaignCrmPort
{
    /// <summary>Hội thoại mang thẻ "Không liên hệ Zalo", ở chính nó hoặc ở khách của nó.</summary>
    Task<IReadOnlySet<Guid>> NoContactAsync(IReadOnlyCollection<Guid> conversationIds, CancellationToken ct);

    /// <summary>
    /// Trong giao dịch giao tin, gọi trước khi đọc thẻ: từ lúc này tới khi commit, việc gắn thẻ "Không liên hệ Zalo" phải chờ.
    /// </summary>
    Task HoldNoContactAsync(CancellationToken ct);

    /// <summary>Các thẻ chọn được người nhận (không gồm "Không liên hệ Zalo"), xếp theo tên.</summary>
    Task<IReadOnlyList<ZaloCampaignCrmTag>> TagsAsync(CancellationToken ct);

    Task<IReadOnlyList<ZaloCampaignTaggedChat>> TaggedAsync(Guid channelId, IReadOnlyCollection<Guid> tagIds, CancellationToken ct);

    /// <summary>Khách còn sống theo mã người chat của một kênh.</summary>
    Task<IReadOnlyDictionary<string, ZaloCampaignCrmCustomer>> CustomersAsync(Guid channelId, IReadOnlyCollection<string> externalIds,
        CancellationToken ct);

    /// <summary>Giữ khách (<c>FOR KEY SHARE</c>) tới khi giao dịch đang chạy kết thúc.</summary>
    Task HoldCustomersAsync(IReadOnlyCollection<Guid> customerIds, CancellationToken ct);
}
