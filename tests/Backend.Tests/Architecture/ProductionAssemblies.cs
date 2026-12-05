using System.Reflection;
using Backend.Data;
using Backend.Modules.Dashboard;

namespace Backend.Tests.Architecture;

internal static class ProductionAssemblies
{
    internal static Assembly Api { get; } = typeof(DashboardController).Assembly;

    internal static IReadOnlyList<Assembly> All { get; } =
    [
        Api,
        typeof(ApplicationUser).Assembly,
        Assembly.Load("Backend.Application"),
        Assembly.Load("Backend.Infrastructure"),
    ];
}
