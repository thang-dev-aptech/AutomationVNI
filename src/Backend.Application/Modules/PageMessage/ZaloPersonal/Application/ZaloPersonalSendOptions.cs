namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Cấu hình "ZaloPersonalSend": công tắc tổng và hạn mức gửi của mỗi tài khoản.</summary>
public sealed class ZaloPersonalSendOptions
{
    public const string Off = "Off", TestOnly = "TestConversations", On = "On";
    private const int DefaultDailyLimit = 200, DefaultMinGapMs = 3000, DefaultOtherChatGapMs = 10000;
    private int dailyLimit = DefaultDailyLimit, minGapMs = DefaultMinGapMs, otherChatGapMs = DefaultOtherChatGapMs;

    public string Mode { get; set; } = Off;
    public Guid[] TestConversationIds { get; set; } = [];
    public int DailyLimit { get => dailyLimit; set => dailyLimit = value > 0 ? value : DefaultDailyLimit; }
    public int MinGapMs { get => minGapMs; set => minGapMs = value > 0 ? value : DefaultMinGapMs; }
    /// <summary>Giãn cách khi đổi sang khách khác; không bao giờ ngắn hơn <see cref="MinGapMs"/>.</summary>
    public int OtherChatGapMs { get => otherChatGapMs; set => otherChatGapMs = value > 0 ? value : DefaultOtherChatGapMs; }

    /// <summary>Giá trị lạ trong cấu hình được coi là tắt.</summary>
    public string EffectiveMode => Mode?.Trim().ToLowerInvariant() switch
    {
        "on" => On,
        "testconversations" => TestOnly,
        _ => Off,
    };

    public bool Allows(Guid conversationId) => EffectiveMode switch
    {
        On => true,
        TestOnly => TestConversationIds.Contains(conversationId),
        _ => false,
    };
}
