using Backend.Data;
using Backend.Modules.Users;
using Backend.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests.Modules.Users;

/// <summary>Audit tài khoản phải chứa trọn email dài tới giới hạn 256 ký tự của Identity.</summary>
public sealed class UserManagementAuditColumnTests : IAsyncLifetime
{
    private readonly PostgresTestDatabase _database = PostgresTestDatabase.Create();

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Audit_StoresIdentityMaxLengthEmailInActorAndTargetNames()
    {
        var longEmail = new string('a', 244) + "@vni.test"; // 253 ký tự, trong giới hạn Identity 256
        Assert.True(longEmail.Length > 200 && longEmail.Length <= 256);

        await using (var db = new AppDbContext(_database.Options))
        {
            db.Set<UserManagementAuditModel>().Add(new UserManagementAuditModel
            {
                ActorUserId = Guid.NewGuid(),
                ActorName = longEmail,
                TargetUserId = Guid.NewGuid(),
                TargetEmail = longEmail,
                TargetName = longEmail,
                Action = "Update"
            });
            await db.SaveChangesAsync();
        }

        await using var check = new AppDbContext(_database.Options);
        var row = await check.Set<UserManagementAuditModel>().AsNoTracking().SingleAsync();
        Assert.Equal(longEmail, row.ActorName);
        Assert.Equal(longEmail, row.TargetName);
        Assert.Equal(longEmail, row.TargetEmail);
    }
}
