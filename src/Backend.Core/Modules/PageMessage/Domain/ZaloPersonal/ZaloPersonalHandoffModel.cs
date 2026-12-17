namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Thiết bị đã bàn giao từ tiện ích 1.3 sang sổ lời gọi của CRM.</summary>
public sealed class ZaloPersonalHandoffModel
{
    public Guid DeviceId { get; set; }
    public bool HadLegacy { get; set; }
    public string? HaltReason { get; set; }
    public DateTime CompletedAt { get; set; }
}
