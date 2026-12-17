using Microsoft.AspNetCore.Http;

namespace Backend.Modules.PageMessage.ZaloOa.Api;

public sealed class ZaloOaCallbackQueryRestoreMiddleware(RequestDelegate next)
{
    internal const string OriginalQueryKey = "ZaloOa.CallbackOriginalQuery";

    public async Task InvokeAsync(HttpContext context)
    {
        var restore = context.Items.Remove(OriginalQueryKey, out var original)
            && original is QueryString;
        if (restore) context.Request.QueryString = (QueryString)original!;
        try
        {
            await next(context);
        }
        finally
        {
            // Hosting logs run after the pipeline unwinds too, so never leave OAuth values
            // visible on the HttpContext once the callback has finished or failed.
            if (restore) context.Request.QueryString = QueryString.Empty;
        }
    }
}
