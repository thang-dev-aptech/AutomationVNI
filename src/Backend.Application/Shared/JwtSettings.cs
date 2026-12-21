namespace Backend.Shared;

public class JwtSettings
{
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public int AccessTokenMinutes { get; set; } = 60;
}

public class SeedSettings
{
    public string AdminEmail { get; set; } = string.Empty;
    public string AdminPassword { get; set; } = string.Empty;

    /// <summary>Email demo cũ để nhận diện tài khoản cần khoá khi chuyển đổi vai trò.</summary>
    public string ReviewerEmail { get; set; } = string.Empty;
    /// <summary>Mật khẩu demo cũ, không còn được sử dụng.</summary>
    public string ReviewerPassword { get; set; } = string.Empty;
}
