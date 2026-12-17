using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaWebhookPayloadProtector(IDataProtectionProvider provider)
    : IZaloOaWebhookPayloadProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("AutomationVNI.ZaloOa.WebhookPayload.v1");
    public string Protect(string value) => _protector.Protect(value);
    public string Unprotect(string value) => _protector.Unprotect(value);
}
