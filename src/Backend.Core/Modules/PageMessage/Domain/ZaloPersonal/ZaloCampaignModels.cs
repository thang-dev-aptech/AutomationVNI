namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public enum ZaloCampaignStatus { Draft = 1, Active = 2, Paused = 3, Done = 4, Cancelled = 5 }
public enum ZaloCampaignItemStatus { Waiting = 1, Sending = 2, Sent = 3, Failed = 4, Unknown = 5, Skipped = 6, Cancelled = 7, Expired = 8, Excluded = 9 }

/// <summary>Một chiến dịch gửi tin của một tài khoản Zalo cá nhân.</summary>
public sealed class ZaloCampaignModel
{
    public Guid Id { get; set; }
    public Guid SocialChannelId { get; set; }
    public Guid RequestId { get; set; }
    public string Name { get; set; } = string.Empty;
    public ZaloCampaignStatus Status { get; set; }
    public string? PauseReason { get; set; }
    public string? PausedByName { get; set; }
    public string Template { get; set; } = string.Empty;
    public string FallbackName { get; set; } = string.Empty;
    public bool HasImage { get; set; }
    /// <summary>Tên người tạo và tên tài khoản chốt lúc tạo, dùng cho {ten_nhan_vien}, {ten_trang}.</summary>
    public Guid CreatorUserId { get; set; }
    public string CreatorName { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    /// <summary>Người chịu trách nhiệm hiện tại.</summary>
    public Guid SenderUserId { get; set; }
    public string SenderName { get; set; } = string.Empty;
    public DateTime? StartAt { get; set; }
    /// <summary>Phút trong ngày, giờ Việt Nam.</summary>
    public int FromMinute { get; set; }
    public int ToMinute { get; set; }
    public DateTime? StopAfter { get; set; }
    public int Version { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

/// <summary>Một người nhận của chiến dịch.</summary>
public sealed class ZaloCampaignItemModel
{
    public Guid Id { get; set; }
    public Guid CampaignId { get; set; }
    public Guid SocialChannelId { get; set; }
    /// <summary>Không có khoá ngoại: xoá hội thoại không được bị chặn.</summary>
    public Guid PageConversationId { get; set; }
    public bool IsGroup { get; set; }
    public int Position { get; set; }
    public string? Name { get; set; }
    public ZaloCampaignItemStatus Status { get; set; }
    public string? Reason { get; set; }
    public Guid? AttemptId { get; set; }
    public bool EverUnknown { get; set; }
    public bool ResentManually { get; set; }
    public bool Gone { get; set; }
    public DateTime? FirstUnreceivedAt { get; set; }
    public DateTime? SentAt { get; set; }
}

/// <summary>Ảnh của chiến dịch, đã mã hoá.</summary>
public sealed class ZaloCampaignImageModel
{
    public Guid CampaignId { get; set; }
    public string Extension { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public int Size { get; set; }
    public byte[] EncryptedContent { get; set; } = [];
}
