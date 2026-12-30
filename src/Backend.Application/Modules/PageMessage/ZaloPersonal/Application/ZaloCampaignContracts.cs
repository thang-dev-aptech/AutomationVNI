namespace Backend.Modules.PageMessage.ZaloPersonal.Application;

/// <summary>Vì sao chiến dịch đang tạm dừng.</summary>
public static class ZaloCampaignPause
{
    public const string NguoiDung = "nguoi-dung", DungAnToan = "dung-an-toan", NgatKetNoi = "ngat-ket-noi", NguoiGui = "nguoi-gui",
        ChoXacNhan = "cho-xac-nhan";
}

/// <summary>Lý do của mục, ngoài các mã lấy từ lượt gửi.</summary>
public static class ZaloCampaignItemReasons
{
    public const string KhongConChat = "khong-con-chat", QuaDai = "qua-dai";
}
