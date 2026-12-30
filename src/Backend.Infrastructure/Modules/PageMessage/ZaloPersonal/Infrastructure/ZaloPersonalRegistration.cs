using Microsoft.Extensions.DependencyInjection.Extensions;
using Backend.Modules.PageMessage.ZaloPersonal.Application;

namespace Backend.Modules.PageMessage.ZaloPersonal.Infrastructure;

public static class ZaloPersonalRegistration
{
    public static IServiceCollection AddZaloPersonal(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("ZaloPersonal:Enabled")) return services;
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IZaloPersonalStore, EfZaloPersonalStore>();
        services.AddScoped<ZaloPersonalService>();
        services.AddScoped<IZaloPersonalPeopleStore, EfZaloPersonalPeopleStore>();
        // Gửi tin: sổ, hai kho và đường nhận tin dùng chung một DbContext của scope; thiếu sổ thì tin thấy lại không được khớp.
        // Nơi lưu khoá mã hoá theo cấu hình chung của ứng dụng; mất khoá thì nội dung tạm coi như đã xoá.
        services.AddDataProtection();
        services.TryAddSingleton<IZaloPersonalSendProtector, ZaloPersonalSendProtector>();
        services.TryAddSingleton<ZaloPersonalSendSignal>();
        services.AddScoped<ZaloPersonalSendLedger>();
        // Chiến dịch chạy mọi thao tác ghi trong khung khoá kênh của kho gửi, nên hai tên trỏ cùng một thể hiện.
        services.AddScoped<EfZaloPersonalSendStore>();
        services.AddScoped<IZaloPersonalSendStore>(x => x.GetRequiredService<EfZaloPersonalSendStore>());
        services.AddScoped<IZaloCampaignStore, EfZaloCampaignStore>();
        if (configuration.GetValue("ZaloPersonalSend:Worker:Enabled", true)) services.AddHostedService<ZaloPersonalSendWorker>();
        // Xoá lịch sử chat (pha 2) chạy nền theo lô.
        services.AddScoped<ZaloPersonalPurgeRunner>();
        if (configuration.GetValue("ZaloPersonal:PurgeWorker:Enabled", true)) services.AddHostedService<ZaloPersonalPurgeWorker>();
        return services;
    }
}
