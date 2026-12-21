using Backend.Data;
using Backend.Shared;
using Backend.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Backend.Tests.Modules.Users;

public sealed class IdentitySeederViewerRemovalTests
{
    private const string Demo = "demo@example.test";

    [Fact]
    public async Task ConvertsOnlyLegacyMembers_AndIsIdempotent_WhenEmailIsReused()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var services = Provider(database, Demo);
        var ids = await PrepareAsync(services);
        var before = await SnapshotAsync(services);
        await IdentitySeeder.SeedAsync(services);
        var after = await SnapshotAsync(services);
        await using (var scope = services.CreateAsyncScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>().RoleExistsAsync(IdentitySeeder.LegacyViewerRole));
        AssertConverted(before, after);
        await IdentitySeeder.SeedAsync(services);
        AssertSnapshotsEqual(after, await SnapshotAsync(services));
        await using (var scope = services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.DeleteAsync((await users.FindByIdAsync(ids["D"].ToString()))!)).Succeeded);
            var replacement = new ApplicationUser { UserName = Demo, Email = Demo };
            Assert.True((await users.CreateAsync(replacement)).Succeeded);
            Assert.True((await users.AddToRoleAsync(replacement, "Reviewer")).Succeeded);
        }
        var reused = await SnapshotAsync(services);
        await IdentitySeeder.SeedAsync(services);
        AssertSnapshotsEqual(reused, await SnapshotAsync(services));
    }

    [Theory]
    [InlineData("")]
    [InlineData("missing@example.test")]
    public async Task MissingDemoIsNotCreated_AndNonViewerDemoIsUntouched(string configuredEmail)
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var services = Provider(database, configuredEmail);
        await PrepareAsync(services, includeDemo: false);
        var before = await SnapshotAsync(services);
        await IdentitySeeder.SeedAsync(services);
        var after = await SnapshotAsync(services);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal("Reviewer", after["V"].Roles);
        Assert.Equal(before["R"], after["R"]);
    }

    [Fact]
    public async Task DemoEmailOnNonViewerDoesNotChangeAccount()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var services = Provider(database, "r@example.test");
        await PrepareAsync(services);
        var before = await SnapshotAsync(services);
        await IdentitySeeder.SeedAsync(services);
        Assert.Equal(before["R"], (await SnapshotAsync(services))["R"]);
    }

    [Fact]
    public async Task FailureDeletingRoleRollsBackAllChanges_ThenRetrySucceeds()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var interceptor = new FailRoleDeletion();
        await using var services = Provider(database, Demo, interceptor);
        await PrepareAsync(services);
        var before = await SnapshotAsync(services);
        interceptor.Enabled = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => IdentitySeeder.SeedAsync(services));
        AssertSnapshotsEqual(before, await SnapshotAsync(services));
        await using (var scope = services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>().RoleExistsAsync(IdentitySeeder.LegacyViewerRole));
        interceptor.Enabled = false;
        await IdentitySeeder.SeedAsync(services);
        AssertConverted(before, await SnapshotAsync(services));
    }

    [Fact]
    public async Task ConcurrentRunsSerializeAndDoNotRepeatConversion()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        var counter = new StampCounter();
        await using var services = Provider(database, Demo, counter);
        var ids = await PrepareAsync(services);
        var before = await SnapshotAsync(services);
        counter.Enabled = true;
        await Task.WhenAll(IdentitySeeder.SeedAsync(services), IdentitySeeder.SeedAsync(services));
        counter.Enabled = false;
        var after = await SnapshotAsync(services);
        AssertConverted(before, after);
        foreach (var name in new[] { "V", "VA", "VR", "D" }) Assert.Equal(1, counter.Counts.GetValueOrDefault(ids[name]));
        foreach (var name in new[] { "R", "A", "N" }) Assert.Equal(0, counter.Counts.GetValueOrDefault(ids[name]));
        await IdentitySeeder.SeedAsync(services);
        AssertSnapshotsEqual(after, await SnapshotAsync(services));
    }

    private static ServiceProvider Provider(PostgresTestDatabase database, string email, SaveChangesInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options =>
        {
            options.UseNpgsql(database.ConnectionString);
            if (interceptor is not null) options.AddInterceptors(interceptor);
        });
        services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>().AddEntityFrameworkStores<AppDbContext>();
        services.Configure<SeedSettings>(settings => settings.ReviewerEmail = email);
        return services.BuildServiceProvider();
    }

    private static async Task<Dictionary<string, Guid>> PrepareAsync(ServiceProvider services, bool includeDemo = true)
    {
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        foreach (var name in new[] { "Admin", "Reviewer", IdentitySeeder.LegacyViewerRole })
            Assert.True((await roles.CreateAsync(new ApplicationRole { Name = name })).Succeeded);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var data = new Dictionary<string, string[]>
        {
            ["V"] = ["Viewer"], ["VA"] = ["Viewer", "Admin"], ["VR"] = ["Viewer", "Reviewer"],
            ["R"] = ["Reviewer"], ["A"] = ["Admin"], ["N"] = []
        };
        if (includeDemo) data["D"] = ["Viewer", "Reviewer", "Admin"];
        var ids = new Dictionary<string, Guid>();
        foreach (var (name, assigned) in data)
        {
            var email = name == "D" ? Demo.ToUpperInvariant() : $"{name.ToLowerInvariant()}@example.test";
            var user = new ApplicationUser { UserName = name, Email = email };
            Assert.True((await users.CreateAsync(user)).Succeeded);
            if (assigned.Length > 0) Assert.True((await users.AddToRolesAsync(user, assigned)).Succeeded);
            ids[name] = user.Id;
        }
        return ids;
    }

    private sealed record State(string Roles, string? Stamp, bool Locked, DateTimeOffset? LockoutEnd);
    private static async Task<Dictionary<string, State>> SnapshotAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var users = await manager.Users.ToListAsync();
        var result = new Dictionary<string, State>();
        foreach (var user in users)
            result[user.UserName!] = new State(string.Join(",", (await manager.GetRolesAsync(user)).Order()), user.SecurityStamp, user.LockoutEnabled, user.LockoutEnd);
        return result;
    }

    private static void AssertConverted(Dictionary<string, State> before, Dictionary<string, State> after)
    {
        Assert.Equal("Reviewer", after["V"].Roles);
        Assert.Equal("Admin,Reviewer", after["VA"].Roles);
        Assert.Equal("Reviewer", after["VR"].Roles);
        Assert.Equal("", after["D"].Roles);
        Assert.True(after["D"].Locked);
        Assert.Equal(DateTimeOffset.MaxValue, after["D"].LockoutEnd);
        foreach (var name in new[] { "V", "VA", "VR", "D" }) Assert.NotEqual(before[name].Stamp, after[name].Stamp);
        foreach (var name in new[] { "R", "A", "N" }) Assert.Equal(before[name], after[name]);
    }

    private static void AssertSnapshotsEqual(Dictionary<string, State> expected, Dictionary<string, State> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (name, state) in expected) Assert.Equal(state, actual[name]);
    }

    private sealed class FailRoleDeletion : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<ApplicationRole>().Any(
                    entry => entry.State == EntityState.Deleted && entry.Entity.Name == IdentitySeeder.LegacyViewerRole))
                throw new InvalidOperationException("Injected deletion failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class StampCounter : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public System.Collections.Concurrent.ConcurrentDictionary<Guid, int> Counts { get; } = new();
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled)
                foreach (var entry in eventData.Context!.ChangeTracker.Entries<ApplicationUser>())
                    if (entry.State == EntityState.Modified && entry.Property(x => x.SecurityStamp).OriginalValue != entry.Entity.SecurityStamp)
                        Counts.AddOrUpdate(entry.Entity.Id, 1, (_, count) => count + 1);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
