namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Trạng thái gửi tin của một tài khoản; không có nội dung tin.</summary>
public sealed class ZaloPersonalSendStateModel
{
    public Guid SocialChannelId { get; set; }
    public bool Enabled { get; set; }
    public string? PauseReason { get; set; }
    public DateTime? PausedAt { get; set; }
    public DateOnly? Day { get; set; }
    public int ClaimedToday { get; set; }
    /// <summary>Lượt chiến dịch máy đã nhận trong <see cref="Day"/>.</summary>
    public int CampaignClaimedToday { get; set; }
    public DateTime? CampaignNotBefore { get; set; }
    public DateTime? LastClaimAt { get; set; }
    public int UnknownStreak { get; set; }
    public Guid? TurnAttemptId { get; set; }
    public int TurnIdleMs { get; set; }
    public DateTime? TurnCheckedAt { get; set; }
}

/// <summary>Mã xin nhận lượt đã bị từ chối.</summary>
public sealed class ZaloPersonalSendRefusedNonceModel
{
    public Guid SocialChannelId { get; set; }
    public Guid Nonce { get; set; }
    public DateTime CreatedAt { get; set; }
}
