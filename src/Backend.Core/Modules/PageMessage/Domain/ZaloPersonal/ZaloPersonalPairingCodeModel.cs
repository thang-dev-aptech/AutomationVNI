namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

public sealed class ZaloPersonalPairingCodeModel
{
    public Guid Id { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    /// <summary>
    /// base64url(SHA-256(verifier)) của tiện ích khi dòng này là token ghép một lần (đường không cần mã).
    /// Dòng có Challenge chỉ đổi được bằng token + verifier; dòng không có là mã cũ, chỉ đổi được bằng mã.
    /// </summary>
    public string? Challenge { get; set; }
}
