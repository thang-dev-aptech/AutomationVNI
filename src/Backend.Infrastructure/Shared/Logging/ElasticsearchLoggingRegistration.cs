using System.Net.Http.Headers;
using System.Text;

namespace Backend.Shared.Logging;

public static class ElasticsearchLoggingRegistration
{
    public static void AddElasticsearchShipper(
        this IServiceCollection services, ILoggingBuilder logging, ElasticsearchLoggingOptions options)
    {
        var queue = new ElasticsearchLogQueue(options.MaxQueueSize);
        services.AddSingleton(queue);

        services.AddHttpClient("ElasticsearchLogging", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(Math.Max(1, options.RequestTimeoutSeconds));
            client.DefaultRequestHeaders.Accept.Add(
                new MediaTypeWithQualityHeaderValue("application/json"));
            var token = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{options.User}:{options.Password}"));
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Basic", token);
        });

        // Provider gắn vào logging pipeline (cùng queue singleton dùng cho shipper + unhandled hooks).
        logging.AddProvider(new ElasticsearchLoggerProvider(queue, options));
        services.AddHostedService<ElasticsearchLogShipper>();

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                if (args.ExceptionObject is not Exception ex) return;
                queue.TryEnqueue(new ElasticsearchLogEntry
                {
                    Timestamp = DateTime.UtcNow.ToString("o"),
                    Level = "ERROR",
                    Service = options.ServiceName,
                    Environment = options.Environment,
                    Message = LogFieldRedactor.RedactMessage(
                        $"Unhandled exception: {ex.Message}"),
                    Logger = "AppDomain.UnhandledException",
                    Error = new ElasticsearchErrorInfo
                    {
                        Type = ex.GetType().FullName,
                        Message = LogFieldRedactor.RedactMessage(ex.Message),
                        StackTrace = ex.ToString(),
                    },
                });
            }
            catch (Exception logEx)
            {
                Console.Error.WriteLine(
                    $"[es-logging] UnhandledException hook failed: {logEx.GetType().Name}: {logEx.Message}");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try
            {
                var ex = args.Exception.GetBaseException();
                queue.TryEnqueue(new ElasticsearchLogEntry
                {
                    Timestamp = DateTime.UtcNow.ToString("o"),
                    Level = "ERROR",
                    Service = options.ServiceName,
                    Environment = options.Environment,
                    Message = LogFieldRedactor.RedactMessage(
                        $"Unobserved task exception: {ex.Message}"),
                    Logger = "TaskScheduler.UnobservedTaskException",
                    Error = new ElasticsearchErrorInfo
                    {
                        Type = ex.GetType().FullName,
                        Message = LogFieldRedactor.RedactMessage(ex.Message),
                        StackTrace = args.Exception.ToString(),
                    },
                });
                args.SetObserved();
            }
            catch (Exception logEx)
            {
                Console.Error.WriteLine(
                    $"[es-logging] UnobservedTaskException hook failed: {logEx.GetType().Name}: {logEx.Message}");
            }
        };
    }
}
