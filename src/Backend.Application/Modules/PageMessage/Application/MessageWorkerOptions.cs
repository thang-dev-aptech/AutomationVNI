namespace Backend.Modules.PageMessage.Application;

public class MessageWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int ReconcileIntervalMinutes { get; set; } = 30;
    public int RecentConversationLimit { get; set; } = 100;
}

/// <summary>Đối soát định kỳ để bù các Messenger webhook bị lỡ.</summary>
