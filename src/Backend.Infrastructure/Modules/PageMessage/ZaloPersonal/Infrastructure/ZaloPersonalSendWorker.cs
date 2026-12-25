using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

/// <summary>
/// Mỗi 2 giây chốt hạn các tài khoản còn lượt gửi dở hoặc còn nội dung quá hạn. Chạy ở mọi mức công tắc, kể cả tắt:
/// lượt đã nhận vẫn phải có kết quả và nội dung tạm vẫn phải được xoá. Lỗi không làm sập host.
/// </summary>
public sealed class ZaloPersonalSendWorker(IServiceScopeFactory scopeFactory, ILogger<ZaloPersonalSendWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> due;
        using (var scope = scopeFactory.CreateScope())
            due = await scope.ServiceProvider.GetRequiredService<IZaloPersonalSendStore>().ListDueChannelsAsync(ct);
        foreach (var channelId in due)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IZaloPersonalSendStore>().SettleAsync(channelId, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Report(ex); }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { Report(ex); }
            try { await Task.Delay(Every, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    // Không ghi thông điệp lỗi: có thể chứa dữ liệu của dòng.
    private void Report(Exception ex) => logger.LogError("Zalo personal send worker error {ErrorType}", ex.GetType().Name);
}
