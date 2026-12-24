namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Một giấy phép gọi chủ động (group-history, group-names, group-members, contact-list, group-list, old-messages, friend-lookup hoặc friend-request) và kết quả của nó.</summary>
public sealed class ZaloPersonalActiveCallModel
{
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid Nonce { get; set; }
    public string Kind { get; set; } = string.Empty;
    /// <summary>Dòng chờ kết bạn mà giấy phép này phục vụ; chỉ có ở friend-lookup và friend-request.</summary>
    public Guid? ItemId { get; set; }
    public DateTime GrantedAt { get; set; }
    public DateTime NotAfter { get; set; }
    public string? Outcome { get; set; }
    public int? ErrorCode { get; set; }
    public DateTime? ResultAt { get; set; }
}
