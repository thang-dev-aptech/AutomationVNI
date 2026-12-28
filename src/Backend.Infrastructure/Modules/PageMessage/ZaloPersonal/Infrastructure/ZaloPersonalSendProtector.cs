using System.Security.Cryptography;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>Mã hoá nội dung tạm của lượt gửi. Khoá mất thì nội dung cũ coi như đã xoá.</summary>
public sealed class ZaloPersonalSendProtector(IDataProtectionProvider provider) : IZaloPersonalSendProtector
{
    private readonly IDataProtector protector = provider.CreateProtector("ZaloPersonal.Send.v1");

    public string Protect(string text) => protector.Protect(text);

    public string? Unprotect(string? value)
    {
        if (value is null) return null;
        try { return protector.Unprotect(value); }
        catch (CryptographicException) { return null; }
    }

    public byte[] Protect(byte[] content) => protector.Protect(content);

    public byte[]? Unprotect(byte[] content)
    {
        try { return protector.Unprotect(content); }
        catch (CryptographicException) { return null; }
    }
}
