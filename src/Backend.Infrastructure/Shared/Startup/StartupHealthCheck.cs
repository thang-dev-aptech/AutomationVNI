using Backend.Data;
using Backend.Modules.SocialChannel;
using Backend.Shared.Querying;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Backend.Shared.Startup;

/// <summary>
/// Soi cấu hình một lượt lúc khởi động và KÊU TO những gì thiếu.
///
/// ═══ VÌ SAO ═══
///
/// Hệ thống này hỏng câm rất giỏi. Thiếu khoá AI khiến các luồng sinh nội dung không thể dùng AI,
/// dù ứng dụng vẫn khởi động.
///
/// Ba lỗi đó đều đã xảy ra thật trong lúc dựng. Không cái nào ném exception.
///
/// Đặc biệt nguy khi lên VPS: khoá API có thể nằm trong user-secrets — thứ KHÔNG theo git.
///
/// KHÔNG chặn khởi động. Nửa hệ thống vẫn dùng được khi thiếu vài thứ; chặn thì mất luôn phần
/// còn lại. Chỉ ghi log ở mức Error để không ai bỏ sót.
/// </summary>
public class StartupHealthCheck(
    IServiceScopeFactory scopeFactory,
    IWebHostEnvironment env,
    ILogger<StartupHealthCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        // Chờ migration và seed xong rồi mới đếm nguồn.
        try { await Task.Delay(TimeSpan.FromSeconds(25), ct); }
        catch (OperationCanceledException) { return; }

        await CheckAsync(ct);
    }

    internal async Task CheckAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        var warnings = new List<string>();

        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var lowerMatches = await db.Database.SqlQueryRaw<bool>(
                """SELECT lower('ĐÀ NẴNG') = 'đà nẵng' AS "Value" """).SingleAsync(ct);
            if (!lowerMatches)
                problems.Add("PostgreSQL lower('ĐÀ NẴNG') không trả về 'đà nẵng' → tìm kiếm tiếng Việt "
                             + "không phân biệt hoa thường có thể sai. Tạo database với locale ICU vi-VN "
                             + "theo docs/DEPLOY_VPS.md.");

            var collation = PageOrdering.VietnameseCollation;
            var collationExists = await db.Database.SqlQuery<bool>(
                $"""SELECT pg_catalog.to_regcollation({collation}) IS NOT NULL AS "Value" """).SingleAsync(ct);
            if (!collationExists)
                problems.Add($"PostgreSQL thiếu collation {collation} → sắp xếp A→Z tiếng Việt có thể lỗi. "
                             + "Kiểm tra migration PostgresBaseline và search_path.");

        }
        catch (Exception ex)
        {
            warnings.Add($"Không kiểm được CSDL lúc khởi động: {ex.Message}");
        }

        Report(problems, warnings);
    }

    private void Report(List<string> problems, List<string> warnings)
    {
        if (problems.Count == 0 && warnings.Count == 0)
        {
            logger.LogInformation("Kiểm khởi động: mọi thứ sẵn sàng (môi trường {Env})", env.EnvironmentName);
            return;
        }

        foreach (var w in warnings) logger.LogWarning("Kiểm khởi động — {Warning}", w);

        if (problems.Count == 0) return;

        // Gộp thành MỘT khối để không bị trôi giữa hàng trăm dòng log EF.
        var body = string.Join("\n", problems.Select((p, i) => $"  {i + 1}. {p}"));
        logger.LogError(
            "\n"
            + "════════════════════════════════════════════════════════════════\n"
            + " HỆ THỐNG CHƯA CHẠY ĐỦ — {Count} vấn đề (môi trường {Env})\n"
            + "════════════════════════════════════════════════════════════════\n"
            + "{Body}\n"
            + "════════════════════════════════════════════════════════════════",
            problems.Count, env.EnvironmentName, body);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
