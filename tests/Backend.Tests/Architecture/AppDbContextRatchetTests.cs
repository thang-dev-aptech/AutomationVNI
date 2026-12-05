using System.Reflection;
using System.Runtime.CompilerServices;
using Backend.Data;
using Mono.Cecil;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class AppDbContextRatchetTests
{
    [Fact]
    public void ProductionDependenciesMatchBaseline()
    {
        var expected = File.ReadAllLines(FindBaseline());
        Assert.Equal(expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), expected);

        var actual = FindConsumers(ProductionAssemblies.All, typeof(IAppDbContext));
        Assert.NotEmpty(actual);
        var (unexpected, missing) = Compare(expected, actual);
        Assert.True(unexpected.Length == 0 && missing.Length == 0,
            $"Unexpected: [{string.Join(", ", unexpected)}]\nMissing: [{string.Join(", ", missing)}]");

        Assert.Same(ProductionAssemblies.Infrastructure, typeof(AppDbContext).Assembly);
        var outsideInfrastructure = ProductionAssemblies.All
            .Where(assembly => assembly != ProductionAssemblies.Infrastructure);
        var concreteConsumers = FindConsumers(outsideInfrastructure, typeof(AppDbContext));
        Assert.True(concreteConsumers.Length == 0,
            $"AppDbContext dependencies outside Infrastructure: [{string.Join(", ", concreteConsumers)}]");
    }

    [Fact]
    public void NewConsumerIsReportedUnderItsSourceType()
    {
        var fixtureName = typeof(UnexpectedConsumer<>).FullName!;
        var actual = FindConsumers([typeof(UnexpectedConsumer<>).Assembly], typeof(IAppDbContext))
            .Where(name => name.StartsWith(fixtureName, StringComparison.Ordinal));

        var (unexpected, missing) = Compare([], actual);

        Assert.True(unexpected.SequenceEqual([fixtureName], StringComparer.Ordinal),
            $"Expected [{fixtureName}], found [{string.Join(", ", unexpected)}]");
        Assert.Empty(missing);
    }

    [Fact]
    public void RemovedConsumerIsReportedAsMissing()
    {
        var (unexpected, missing) = Compare(["Fixture.RemovedConsumer"], []);

        Assert.Empty(unexpected);
        Assert.Equal(["Fixture.RemovedConsumer"], missing);
    }

    private static string[] FindConsumers(IEnumerable<Assembly> assemblies, Type context)
    {
        var contextName = context.FullName!;
        var consumers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            using var module = ArchRules.ReadModule(assembly);
            foreach (var type in module.GetTypes())
            {
                if (ArchRules.TypeReferences(type).ContainsKey(contextName))
                    consumers.Add(SourceType(type).FullName.Replace('/', '+'));
            }
        }

        return consumers.ToArray();
    }

    private static TypeDefinition SourceType(TypeDefinition type)
    {
        // State machines for lambdas can be nested in a display class and omit the attribute.
        while (type.DeclaringType is TypeDefinition enclosing
               && (type.Name.StartsWith('<') || type.CustomAttributes.Any(attribute =>
                   attribute.AttributeType.FullName == typeof(CompilerGeneratedAttribute).FullName)))
        {
            type = enclosing;
        }

        return type;
    }

    private static (string[] Unexpected, string[] Missing) Compare(
        IEnumerable<string> expected, IEnumerable<string> actual)
        => (actual.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            expected.Except(actual, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

    private static string FindBaseline()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "docs", "arch", "arch-onion-05", "iappdbcontext-baseline.txt");
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException("iappdbcontext-baseline.txt");
    }

    private sealed class UnexpectedConsumer<T>
    {
        // The context is visible only in IL inside the compiler-generated async lambda.
        public static Func<Task> Create() => async () =>
        {
            await Task.Yield();
            GC.KeepAlive(typeof(IAppDbContext));
        };
    }
}
