namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Cấu hình "ZaloCampaign": công tắc tổng của chiến dịch.</summary>
public sealed class ZaloCampaignOptions
{
    public const string Off = "Off", Groups = "Groups", On = "On";

    public string Mode { get; set; } = Off;

    /// <summary>Giá trị lạ trong cấu hình được coi là tắt.</summary>
    public string EffectiveMode => Mode?.Trim().ToLowerInvariant() switch
    {
        "on" => On,
        "groups" => Groups,
        _ => Off,
    };

    public bool Allows(bool isGroup) => EffectiveMode switch
    {
        On => true,
        Groups => isGroup,
        _ => false,
    };
}
