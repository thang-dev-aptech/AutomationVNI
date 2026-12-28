namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>Ảnh tạm của một lượt gửi. Chỉ tồn tại khi lượt còn mở.</summary>
public sealed class ZaloPersonalSendImageModel
{
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public byte[] EncryptedContent { get; set; } = [];
    /// <summary>jpg | png | webp, theo byte đầu của ảnh.</summary>
    public string Extension { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Số byte của ảnh gốc.</summary>
    public int Size { get; set; }
}
