using Backend.Data;
using Backend.Modules.ContentCrawl;
using Backend.Modules.NewsSite;
using Backend.Shared.Ai;
using Backend.Shared.Startup;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Backend.Tests.Data.Postgres;

public sealed class StartupHealthCheckTests
{
    [Fact]
    public async Task CLibcLocaleReportsIncorrectVietnameseLowercase()
    {
        await using var database = await PostgresTestDatabase.CreateWithCLocaleAsync();
        await using (var db = new AppDbContext(database.Options))
            await db.Database.MigrateAsync();

        var messages = await CheckStartupAsync(database);

        Assert.Contains(messages, entry => entry.Level == LogLevel.Error &&
            entry.Message.Contains("PostgreSQL lower('ĐÀ NẴNG') không trả về 'đà nẵng'"));
        Assert.DoesNotContain(messages, entry => entry.Message.Contains("PostgreSQL thiếu collation"));
    }

    [Fact]
    public async Task MissingVietnameseCollationReportsSortingError()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using (var db = new AppDbContext(database.Options))
            await db.Database.ExecuteSqlRawAsync("DROP COLLATION vi_icu");

        var messages = await CheckStartupAsync(database);

        Assert.Contains(messages, entry => entry.Level == LogLevel.Error &&
            entry.Message.Contains("PostgreSQL thiếu collation vi_icu"));
        Assert.DoesNotContain(messages, entry => entry.Message.Contains("PostgreSQL lower("));
    }

    [Fact]
    public async Task MigratedFixtureReportsNoPostgresLocaleProblems()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();

        var messages = await CheckStartupAsync(database);

        Assert.DoesNotContain(messages, entry =>
            entry.Message.Contains("PostgreSQL") || entry.Message.Contains("Không kiểm được CSDL"));
    }

    private static async Task<List<(LogLevel Level, string Message)>> CheckStartupAsync(PostgresTestDatabase database)
    {
        using var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(database.Options))
            .BuildServiceProvider();
        var env = new TestEnvironment();
        var logger = new RecordingLogger();
        var check = new StartupHealthCheck(
            services.GetRequiredService<IServiceScopeFactory>(),
            new AvailableAi(),
            Options.Create(new ContentCrawlOptions()),
            Options.Create(new NewsSiteOptions { Enabled = false }),
            env,
            logger);
        await check.CheckAsync(CancellationToken.None);
        return logger.Messages;
    }

    private sealed class RecordingLogger : ILogger<StartupHealthCheck>
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add((logLevel, formatter(state, exception)));
    }

    private sealed class AvailableAi : IAiJudgeService
    {
        public bool IsAvailable(string? provider = null) => true;
        public Task<string?> AskAsync(string systemPrompt, string userPrompt, int maxTokens,
            double temperature, TimeSpan? timeout, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Backend.Tests";
        public string ContentRootPath { get; set; } = "";
        public string WebRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
