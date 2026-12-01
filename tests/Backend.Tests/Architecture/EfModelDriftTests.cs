using Backend.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Backend.Tests.Architecture;

/// <summary>
/// Probe drift model EF trên đúng kiểu AppDbContext (đọc AppDbContextModelSnapshot).
/// </summary>
public sealed class EfModelDriftTests
{
    [Fact]
    public void Control_HasPendingModelChanges_IsFalse()
    {
        using var db = CreateContext(drift: false);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void AddedShadowProperty_HasPendingModelChanges_IsTrue()
    {
        using var db = CreateContext(drift: true);
        Assert.True(db.Database.HasPendingModelChanges());
    }

    private static AppDbContext CreateContext(bool drift)
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var builder = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection);
        if (drift)
            builder.ReplaceService<IModelCustomizer, DriftProbeModelCustomizer>();
        return new AppDbContext(builder.Options);
    }

    /// <summary>
    /// Giữ cấu hình gốc qua base.Customize, rồi thêm đúng một shadow property.
    /// </summary>
    private sealed class DriftProbeModelCustomizer : RelationalModelCustomizer
    {
        public DriftProbeModelCustomizer(ModelCustomizerDependencies dependencies)
            : base(dependencies)
        {
        }

        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Entity<ApplicationUser>().Property<string>("OnionDriftProbe");
        }
    }
}
