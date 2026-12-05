namespace Backend.Modules.PageMetrics;

public class PageMetricsOptions
{
    /// <summary>Tắt thì dashboard hiện số của lần đồng bộ cuối, không tự làm mới.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Số giờ giữa hai lượt. 6 tiếng = 4 lượt/ngày, đủ để số trong ngày không quá cũ.</summary>
    public int IntervalHours { get; set; } = 6;

    /// <summary>Số bài gần nhất quét mỗi page mỗi lượt.</summary>
    /// <remarks>
    /// 100 là cố ý. Đo thật: page nhiều nhất trong 18 page có 57 bài đã đồng bộ, và bài cũ hơn
    /// một tháng gần như không còn phát sinh tương tác. Quét sâu hơn chỉ tốn lượt gọi API để
    /// xác nhận những con số không đổi.
    /// </remarks>
    public int MaxPostsPerChannel { get; set; } = 100;
}

/// <summary>
/// Chạy đồng bộ chỉ số theo chu kỳ.
///
/// Lượt ĐẦU TIÊN chạy ngay sau khi khởi động chứ không đợi hết chu kỳ — máy mới dựng lên mà
/// dashboard trống trơn 6 tiếng thì người ta tưởng tính năng hỏng.
/// </summary>
