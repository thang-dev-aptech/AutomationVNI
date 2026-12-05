using Npgsql;

namespace Backend.DataMigration;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (args.Length == 6)
        {
            for (var i = 0; i < args.Length; i += 2)
                options.TryAdd(args[i], args[i + 1]);
        }

        if (!options.TryGetValue("--source", out var source) || string.IsNullOrWhiteSpace(source)
            || !options.TryGetValue("--target", out var target) || string.IsNullOrWhiteSpace(target)
            || !options.TryGetValue("--report", out var report) || string.IsNullOrWhiteSpace(report))
        {
            Console.Error.WriteLine("Usage: --source <sqlite-file> --target <npgsql-conn> --report <new-json-file>");
            return 1;
        }

        try
        {
            return await SqliteToPostgresCopier.CopyAsync(source, target, report, Console.Error);
        }
        catch (Exception error)
        {
            // Provider errors, including parsing and COPY failures, can include source data or credentials.
            var message = error is MigrationException migration ? migration.Message : "Migration failed.";
            var cause = error.GetBaseException();
            var category = cause is PostgresException postgres ? postgres.SqlState : cause.GetType().Name;
            Console.Error.WriteLine($"{message} ({category})");
            return 1;
        }
    }
}
