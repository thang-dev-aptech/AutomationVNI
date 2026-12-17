namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Trạng thái dừng an toàn của sổ lời gọi chủ động, một dòng mỗi kênh.</summary>
public sealed class ZaloPersonalActiveCallStateModel
{
    public Guid SocialChannelId { get; set; }
    public string? HaltReason { get; set; }
    public int HaltSeq { get; set; }
    public DateTime? HaltAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>Trước mốc này CRM không cấp giấy phép vì có thể còn lời gọi của bản 1.3.</summary>
    public DateTime? LegacyQuietUntil { get; set; }
}
