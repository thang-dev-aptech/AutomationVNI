namespace Backend.Modules.PageMessage.ZaloOa.Application;

public sealed class ZaloOaOptions
{
    public bool Enabled { get; set; }
    public string AppId { get; set; } = string.Empty;
    public string AppSecret { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public string AuthorizationUrl { get; set; } = string.Empty;
    public string FrontendResultUrl { get; set; } = string.Empty;
    public string KeyRingPath { get; set; } = string.Empty;
    public string OaSecretKey { get; set; } = string.Empty;
    public int WebhookMaxAgeMinutes { get; set; } = 180;
}
