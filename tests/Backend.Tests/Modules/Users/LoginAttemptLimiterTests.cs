using Backend.Modules.Auth;
using Xunit;

namespace Backend.Tests.Modules.Users;

public sealed class LoginAttemptLimiterTests
{
    private readonly Clock _clock = new();
    private readonly LoginAttemptLimiter _limiter;

    public LoginAttemptLimiterTests() => _limiter = new LoginAttemptLimiter(_clock);

    private bool Try(string email = "a@example.test", string? ip = "10.0.0.1") => _limiter.TryBegin(email, ip, out _);

    [Fact]
    public void TenAttemptsPerAddress_ThenWaitUntilTheWindowEnds()
    {
        for (var i = 0; i < 10; i++) Assert.True(Try());
        _clock.Now += TimeSpan.FromMinutes(4);
        Assert.False(_limiter.TryBegin(" A@EXAMPLE.test", "10.0.0.1", out var wait));
        Assert.Equal(TimeSpan.FromMinutes(6), wait);
        Assert.True(Try(ip: "10.0.0.2"));
        Assert.True(Try(email: "b@example.test"));
        _clock.Now += TimeSpan.FromMinutes(6);
        Assert.True(Try());
    }

    [Fact]
    public void RefusedAttempts_DoNotExtendTheWait()
    {
        for (var i = 0; i < 10; i++) Try();
        for (var i = 0; i < 50; i++) Assert.False(Try());
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.True(Try());
    }

    [Fact]
    public void Success_StartsCountingAgain()
    {
        for (var round = 0; round < 3; round++)
        {
            for (var i = 0; i < 9; i++) Assert.True(Try());
            _limiter.Succeeded("a@example.test", "10.0.0.1");
        }
        Assert.True(Try());
    }

    [Fact]
    public void OneAccount_IsLimitedAcrossManyAddresses()
    {
        for (var i = 0; i < 30; i++) Assert.True(Try(ip: "10.0.1." + i));
        Assert.False(Try(ip: "10.0.2.1"));
        Assert.True(Try(email: "b@example.test", ip: "10.0.2.1"));
    }

    [Fact]
    public async Task ParallelAttempts_CannotPassTheLimit()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() => Try())));
        Assert.Equal(10, results.Count(x => x));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
