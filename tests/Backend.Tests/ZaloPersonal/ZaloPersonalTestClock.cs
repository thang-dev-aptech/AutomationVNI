namespace Backend.Tests.ZaloPersonal;

/// <summary>Đồng hồ test chỉ chạy khi được bảo chạy.</summary>
internal sealed class Clock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan amount) => _now += amount;
    public void Set(DateTimeOffset value) => _now = value;
}
