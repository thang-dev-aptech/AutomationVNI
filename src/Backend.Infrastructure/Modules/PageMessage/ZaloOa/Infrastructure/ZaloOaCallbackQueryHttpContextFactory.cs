using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Backend.Modules.PageMessage.ZaloOa.Infrastructure;

public sealed class ZaloOaCallbackQueryHttpContextFactory(IServiceProvider services) : IHttpContextFactory
{
    private const string OriginalQueryKey = "ZaloOa.CallbackOriginalQuery";
    private readonly DefaultHttpContextFactory _inner = new(services);

    public HttpContext Create(IFeatureCollection featureCollection)
    {
        var context = _inner.Create(featureCollection);
        var path = context.Request.Path.Value;
        if (path is not null
            && string.Equals(path.TrimEnd('/'), "/api/zalo-oa/callback", StringComparison.OrdinalIgnoreCase)
            && context.Request.QueryString.HasValue)
        {
            context.Items[OriginalQueryKey] = context.Request.QueryString;
            context.Request.QueryString = QueryString.Empty;
        }
        return context;
    }

    public void Dispose(HttpContext httpContext) => _inner.Dispose(httpContext);
}
