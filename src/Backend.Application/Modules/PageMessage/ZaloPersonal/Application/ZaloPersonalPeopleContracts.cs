namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Lựa chọn hiện tại: "chua-tra-loi" | "dong-y" | "tu-choi" và số phiên bản.</summary>
public sealed record ZaloPersonalShareState(string Choice, long Version);

public enum ZaloPersonalPeopleStatus { Ok, NotDevice, Conflict, LicenceGone }

public sealed record ZaloPersonalShareReply(ZaloPersonalPeopleStatus Status, ZaloPersonalShareState? State);

public interface IZaloPersonalPeopleStore
{
    /// <summary>null: máy không còn hiệu lực hoặc không phải của tài khoản này.</summary>
    Task<ZaloPersonalShareState?> GetShareAsync(Guid deviceId, string zaloUserId, CancellationToken ct);

    /// <summary>Bật cần đúng phiên bản; tắt luôn được và luôn tăng phiên bản.</summary>
    Task<ZaloPersonalShareReply> SetShareAsync(Guid deviceId, string zaloUserId, bool agree, long? version, CancellationToken ct);
}
