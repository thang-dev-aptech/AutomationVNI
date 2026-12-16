using System.Security.Claims;
using Backend.Modules.PageMessage.ZaloPersonal.Application;
using Microsoft.AspNetCore.Authorization;

namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

/// <summary>
/// Policy "Ghép Zalo cá nhân": Admin, hoặc nhân viên có quyền còn hiệu lực. Quyền của nhân viên đọc từ cơ sở dữ liệu
/// ở mỗi request (không nằm trong JWT), nên Admin thu hồi là request kế tiếp bị 403 ngay.
/// </summary>
public static class ZaloPersonalPairerAuthorization
{
    public const string PolicyName = "ZaloPersonalPairer";

    public static IServiceCollection AddZaloPersonalPairerAuthorization(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, ZaloPersonalPairerHandler>();
        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new ZaloPersonalPairerRequirement()));
        return services;
    }
}

public sealed class ZaloPersonalPairerRequirement : IAuthorizationRequirement;

public sealed class ZaloPersonalPairerHandler(ZaloPersonalService service) : AuthorizationHandler<ZaloPersonalPairerRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ZaloPersonalPairerRequirement requirement)
    {
        // Mã thiết bị không bao giờ là người dùng CRM.
        if (context.User.HasClaim(x => x.Type == "device_id")) return;
        if (!Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)) return;
        if (context.User.IsInRole("Admin"))
        {
            context.Succeed(requirement);
            return;
        }
        var ct = context.Resource is HttpContext http ? http.RequestAborted : CancellationToken.None;
        if ((await service.GetPermissionsAsync(userId, ct)).CanPair) context.Succeed(requirement);
    }
}
