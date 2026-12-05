using Microsoft.Extensions.Options;

namespace Backend.Modules.PageMetrics;

public class PageMetricsWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PageMetricsOptions> options,
    ILogger<PageMetricsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var opt = options.Value;
        if (!opt.Enabled)
        {
            logger.LogInformation("Đồng bộ chỉ số page: đang TẮT (PageMetrics:Enabled = false)");
            return;
        }

        // Chờ migration và seed xong. Chạy sớm hơn thì truy vấn đầu tiên đâm vào bảng chưa tồn tại.
        try { await Task.Delay(TimeSpan.FromSeconds(40), ct); }
        catch (OperationCanceledException) { return; }

        var interval = TimeSpan.FromHours(Math.Max(1, opt.IntervalHours));

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<PageMetricsSyncService>();
                var result = await svc.SyncAllAsync(opt.MaxPostsPerChannel, ct);

                if (result.Failed > 0)
                {
                    // Mức Warning chứ không phải Information: page hỏng token sẽ đứng im mãi mãi
                    // và dashboard cứ hiện số của tuần trước như thể vẫn đang cập nhật.
                    var names = string.Join(", ",
                        result.Details.Where(x => !x.Ok).Select(x => $"{x.PageName} ({x.Error})"));
                    logger.LogWarning(
                        "Đồng bộ chỉ số: {Failed}/{Total} page HỎNG — {Names}",
                        result.Failed, result.Channels, names);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lượt đồng bộ chỉ số hỏng toàn bộ");
            }

            try { await Task.Delay(interval, ct); }
            catch (OperationCanceledException) { return; }
        }
    }
}
