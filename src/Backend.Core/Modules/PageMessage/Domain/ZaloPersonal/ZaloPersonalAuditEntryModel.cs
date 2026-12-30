namespace Backend.Modules.PageMessage.Domain.ZaloPersonal;

/// <summary>
/// Nhật ký ai ghép, ai cấp quyền, ai thu hồi. Không bao giờ chứa token, verifier, UID Zalo hay số điện thoại.
/// </summary>
public sealed class ZaloPersonalAuditEntryModel
{
    public Guid Id { get; set; }
    public DateTime At { get; set; }
    public Guid ActorUserId { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid? TargetUserId { get; set; }
    public Guid? SocialChannelId { get; set; }
    public Guid? DeviceId { get; set; }
    /// <summary>Với GhepNoi: kênh được tạo mới ở lần ghép này.</summary>
    public bool? NewChannel { get; set; }
}

public static class ZaloPersonalAuditActions
{
    public const string IssuePanelToken = "CapTheBang";
    public const string RevokePanelTokens = "HuyTheBang";
    public const string GrantPairer = "CapQuyen";
    public const string RevokePairer = "ThuHoiQuyen";
    public const string RequestToken = "XinToken";
    public const string Pair = "GhepNoi";
    public const string ConfirmNewAccount = "XacNhanTaiKhoanMoi";
    public const string RevokeDevice = "ThuHoiThietBi";
    public const string Disconnect = "NgatTaiKhoan";
    public const string AcknowledgeStaffChannel = "DaXemTaiKhoanMoi";
    public const string RequestPurge = "YeuCauXoaLichSu";
    public const string PurgeDone = "XoaLichSuXong";
    public const string RequestPurgeAll = "YeuCauXoaToanBo";
    public const string PurgeAllDone = "XoaToanBoXong";
    public const string BatGuiTin = "BatGuiTin";
    public const string TatGuiTin = "TatGuiTin";
    public const string MoLaiGuiTin = "MoLaiGuiTin";
    /// <summary>Nhân viên đã bấm "Khách đã nhận" rồi máy lại báo chắc chắn chưa gửi.</summary>
    public const string GuiTinTraiXacNhan = "GuiTinTraiXacNhan";
    public const string PeopleShareOn = "BatDuaBanBe";
    public const string PeopleShareOff = "TatDuaBanBe";
    public const string TaoChienDich = "TaoChienDich";
    public const string SuaChienDich = "SuaChienDich";
    public const string BatDauChienDich = "BatDauChienDich";
    public const string TamDungChienDich = "TamDungChienDich";
    public const string TiepTucChienDich = "TiepTucChienDich";
    public const string GuiLaiChienDich = "GuiLaiChienDich";
    public const string HuyChienDich = "HuyChienDich";
}
