using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ProjectLayerFixture;

public static class WebRequestConsumer
{
    public static Type GetDependency() => typeof(HttpContext);
}

public static class SqliteConsumer
{
    public const string Dependency = "Microsoft.Data.Sqlite.SqliteConnection";

    public static Type GetDependency() => typeof(SqliteConnection);
}

public static class EfCoreConsumer
{
    public static Type GetDependency() => typeof(DbContext);
}
