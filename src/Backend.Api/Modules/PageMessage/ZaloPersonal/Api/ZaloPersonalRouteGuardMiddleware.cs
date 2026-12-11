namespace Backend.Modules.PageMessage.ZaloPersonal.Api;

public sealed class ZaloPersonalRouteGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("ZaloPersonal:Enabled")
            && context.Request.Path.StartsWithSegments("/api/zalo-personal", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next(context);
    }
}
