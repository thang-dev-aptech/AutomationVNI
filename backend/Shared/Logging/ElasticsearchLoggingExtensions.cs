namespace Backend.Shared.Logging;

public static class ElasticsearchLoggingExtensions
{
    /// <summary>
    /// Gắn ILoggerProvider + background shipper. Console/file logging mặc định của ASP.NET vẫn giữ.
    /// </summary>
    public static WebApplicationBuilder AddElasticsearchLogging(this WebApplicationBuilder builder)
    {
        var options = ElasticsearchLoggingOptions.FromConfiguration(builder.Configuration);
        builder.Services.AddSingleton(options);

        if (!options.Enabled)
            return builder;

        if (!options.IsReady)
        {
            Console.Error.WriteLine(
                "[es-logging] ES_LOGGING_ENABLED=true nhưng thiếu ES_URL / ES_PASSWORD / CF_ACCESS_* — bỏ qua ship ES.");
            return builder;
        }

        builder.Services.AddElasticsearchShipper(builder.Logging, options);
        return builder;
    }
}
