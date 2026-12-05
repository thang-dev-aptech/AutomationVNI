using Backend.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;

// The worktree has no solution file until t3. The factory finds the entry assembly here.
[assembly: WebApplicationFactoryContentRoot(
    "Backend.Api, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null", ".", "Backend.Api.dll", "0")]

namespace Backend.Tests.Architecture;

public sealed class AppDbContextRegistrationTests
{
    [Fact]
    public async Task ProductionHostUsesOneContextPerScope()
    {
        var root = Directory.CreateTempSubdirectory("onion05-db-context-");
        try
        {
            await using var host = new BackendHost(root.FullName);
            await using var first = host.Services.CreateAsyncScope();
            await using var second = host.Services.CreateAsyncScope();

            var firstContext = first.ServiceProvider.GetRequiredService<AppDbContext>();
            var secondContext = second.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Same(firstContext, first.ServiceProvider.GetRequiredService<IAppDbContext>());
            Assert.Same(secondContext, second.ServiceProvider.GetRequiredService<IAppDbContext>());
            Assert.NotSame(firstContext, secondContext);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class BackendHost(string contentRoot) : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            // Minimal hosting reads these settings before the test service callbacks run.
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [HostDefaults.EnvironmentKey] = "Testing",
                    [HostDefaults.ContentRootKey] = contentRoot,
                    ["ConnectionStrings:Default"] = $"Data Source={Path.Combine(contentRoot, "backend.db")};Pooling=False",
                    ["Jwt:SecretKey"] = "test-key-for-the-app-db-context-registration",
                    ["DevSeed:Enabled"] = "false",
                    ["Seed:AdminEmail"] = "",
                    ["Seed:ReviewerEmail"] = "",
                }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(contentRoot);
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }
}
