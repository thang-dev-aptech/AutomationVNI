using Backend.Modules.PageMessage.ZaloOa.Application;

namespace Backend.Modules.PageMessage.ZaloOa.Api;

public sealed class ZaloOaRouteGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (!(configuration.GetValue<bool>("ZaloOa:Enabled"))
            && context.Request.Path.StartsWithSegments("/api/zalo-oa", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next(context);
    }
}
