using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Backend.Modules.Users.Application;
using Backend.Modules.Users.Infrastructure;
using Backend.Application.Auth;

namespace Backend.Data;

public static class PersistenceRegistration
{
    public static IServiceCollection AddBackendPersistence(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:Default is required. Set via environment variable ConnectionStrings__Default, user-secrets, or appsettings.Development.json for local dev.");

        // EF uses the context assembly for migrations and the snapshot by default.
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory")));
        AppDbContext.AddScopedAlias(services);
        services.AddScoped<IUserAdministrationStore, EfUserAdministrationStore>();
        services.AddScoped<IUserSessionStampReader, EfUserSessionStampReader>();
        services.AddScoped<IPanelUserReader, EfPanelUserReader>();

        services
            .AddIdentity<ApplicationUser, ApplicationRole>(options =>
            {
                options.Password.RequireDigit = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireLowercase = false;
                options.User.RequireUniqueEmail = true;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        return services;
    }

    public static async Task MigrateBackendDatabaseAsync(this IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
    }
}

public partial class AppDbContext
{
    internal static void AddScopedAlias(IServiceCollection services)
        => services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
}
