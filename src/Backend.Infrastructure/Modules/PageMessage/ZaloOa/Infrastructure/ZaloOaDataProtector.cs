using Backend.Modules.PageMessage.ZaloOa.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaDataProtector(IDataProtectionProvider provider) : IZaloOaSecretProtector
{
    private readonly IDataProtector _tokens = provider.CreateProtector("AutomationVNI.ZaloOa.Token.v1");
    private readonly IDataProtector _verifiers = provider.CreateProtector("AutomationVNI.ZaloOa.CodeVerifier.v1");
    public string ProtectToken(string value) => _tokens.Protect(value);
    public string UnprotectToken(string value) => _tokens.Unprotect(value);
    public string ProtectVerifier(string value) => _verifiers.Protect(value);
    public string UnprotectVerifier(string value) => _verifiers.Unprotect(value);
}
