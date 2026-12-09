using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Backend.Data;

public static class DeploymentDatabaseProbe
{
    public static async Task<int> RunAsync(IConfiguration configuration, TextWriter output)
    {
        var connectionString = configuration.GetConnectionString("Default");
        var expectedDigest = configuration["EXPECTED_CONNECTION_DIGEST"];
        var emptyDatabase = configuration["EXPECTED_EMPTY_DATABASE"];

        if (string.IsNullOrWhiteSpace(configuration["Jwt:SecretKey"]) ||
            string.IsNullOrWhiteSpace(connectionString))
        {
            output.WriteLine("Database probe needs a JWT key and a PostgreSQL connection string.");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(expectedDigest) == string.IsNullOrWhiteSpace(emptyDatabase))
        {
            output.WriteLine("Database probe requires exactly one deployment mode.");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(expectedDigest) &&
            !Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(connectionString)))
                .Equals(expectedDigest, StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("The preview connection string differs from the running app.");
            return 1;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var cancellationToken = deadline.Token;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                Timeout = 5,
                CommandTimeout = 5
            };
            if (!string.IsNullOrWhiteSpace(emptyDatabase) &&
                (emptyDatabase is "postgres" or "template0" or "template1" ||
                 settings.Database != emptyDatabase))
            {
                output.WriteLine("Initial deployment requires the named dedicated preview database.");
                return 1;
            }

            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(emptyDatabase))
            {
                await using var ping = new NpgsqlCommand(
                    "SELECT current_setting('transaction_read_only') = 'off'", connection);
                if (await ping.ExecuteScalarAsync(cancellationToken) is not true)
                {
                    output.WriteLine("PostgreSQL probe requires a writable session.");
                    return 1;
                }
            }
            else
            {
                const string emptySchema = """
                    SELECT current_database() = @database
                       AND current_setting('transaction_read_only') = 'off'
                       AND current_schema() = 'public'
                       AND has_schema_privilege('public', 'USAGE')
                       AND has_schema_privilege('public', 'CREATE')
                       AND NOT EXISTS (
                           SELECT 1 FROM pg_catalog.pg_namespace
                           WHERE nspname NOT IN ('public', 'information_schema')
                             AND left(nspname, 3) <> 'pg_'
                       )
                       AND NOT EXISTS (
                           SELECT 1 FROM pg_catalog.pg_class
                           WHERE relnamespace = 'public'::regnamespace
                       )
                       AND NOT EXISTS (
                           SELECT 1 FROM pg_catalog.pg_proc
                           WHERE pronamespace = 'public'::regnamespace
                       )
                       AND NOT EXISTS (
                           SELECT 1 FROM pg_catalog.pg_type
                           WHERE typnamespace = 'public'::regnamespace
                       )
                    """;
                await using var check = new NpgsqlCommand(emptySchema, connection);
                check.Parameters.AddWithValue("database", emptyDatabase);
                if (await check.ExecuteScalarAsync(cancellationToken) is not true)
                {
                    output.WriteLine("Initial deployment requires an empty preview database with a writable public schema.");
                    return 1;
                }
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or ArgumentException or OperationCanceledException or TimeoutException)
        {
            output.WriteLine("PostgreSQL probe failed. Check the candidate container network and database credentials.");
            return 1;
        }

        output.WriteLine("PostgreSQL probe passed.");
        return 0;
    }
}
