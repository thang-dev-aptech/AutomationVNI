namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Một giấy phép gọi chủ động (group-history hoặc group-names) và kết quả của nó.</summary>
public sealed class ZaloPersonalActiveCallModel
{
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid DeviceId { get; set; }
    public Guid Nonce { get; set; }
    public string Kind { get; set; } = string.Empty;
    public DateTime GrantedAt { get; set; }
    public DateTime NotAfter { get; set; }
    public string? Outcome { get; set; }
    public int? ErrorCode { get; set; }
    public DateTime? ResultAt { get; set; }
}
