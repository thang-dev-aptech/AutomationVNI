using Backend.Modules.Crm.Customers.Domain;

namespace Backend.Modules.Crm.FriendInvites.Application;

public sealed class FriendInviteOptions
{
    public string Mode { get; set; } = "Off";
    public string[] TestPhones { get; set; } = [];

    /// <summary>Giá trị lạ trong cấu hình được coi là tắt.</summary>
    public string EffectiveMode => Mode?.Trim().ToLowerInvariant() switch
    {
        "on" => On,
        "testphones" => TestOnly,
        _ => Off,
    };

    public const string Off = "Off", TestOnly = "TestPhones", On = "On";

    /// <summary>Thành viên nhóm không có số để đối chiếu với danh sách số thử, nên chỉ mời được khi đã bật hẳn.</summary>
    public bool AllowsMembers => EffectiveMode == On;

    /// <summary>Số này có được mời ở mức cấu hình hiện tại không.</summary>
    public bool Allows(string phoneE164) => EffectiveMode switch
    {
        On => true,
        TestOnly => (TestPhones ?? []).Any(x => VietnamesePhoneNormalizer.TryNormalize(x) == phoneE164),
        _ => false,
    };
}
