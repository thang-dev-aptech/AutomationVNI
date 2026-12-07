using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Xunit;
using DataFixtures = Backend.Modules.Crm.ArchOnion04Fixtures.Application;
using LayerFixtures = Backend.Modules.PageMessage.ArchOnion04Fixtures;

namespace Backend.Tests.Architecture;

public sealed class ArchOnion04LayerTests
{
    private static readonly string[] ModuleNamespaces = ["Backend.Modules.Crm", "Backend.Modules.PageMessage"];
    private static readonly string[] LayerSegments = ["Domain", "Application", "Infrastructure", "Api"];

    [Fact]
    public void ApplicationDataAccessMatchesAllowlist()
    {
        var assembly = ProductionAssemblies.All.Single(assembly => assembly.GetName().Name == "Backend.Application");
        AssertMatchesAllowlist("application-data-access-allowlist.txt", FindDataAccessConsumers(assembly));
    }

    [Fact]
    public void ProductionLayerSegmentsMatchAllowlist()
    {
        var actual = ProductionAssemblies.All.SelectMany(assembly =>
            FindLayerViolations(assembly, assembly.GetName().Name!));
        AssertMatchesAllowlist("layer-segment-allowlist.txt", actual);
    }

    [Fact]
    public void DataAccessDetectorReportsOnlyDeclaredConsumers()
    {
        var actual = FindDataAccessConsumers(typeof(DataFixtures.GenericField).Assembly);
        string[] expected =
        [
            typeof(DataFixtures.AspNetParameter).FullName!,
            typeof(DataFixtures.EfBase).FullName!,
            typeof(DataFixtures.GenericField).FullName!,
            typeof(DataFixtures.Outer.Nested).FullName!,
            typeof(DataFixtures.LambdaBody).FullName!,
            typeof(Backend.Modules.Crm.ArchOnion04RootConsumer).FullName!,
            typeof(Backend.Modules.PageMessage.ArchOnion04RootConsumer).FullName!,
        ];

        Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Backend.Application", typeof(DataFixtures.Outer.Nested), false)]
    [InlineData("Backend.Application", typeof(LayerFixtures.Application.Infrastructure.MisplacedType), true)]
    [InlineData("Backend.Application", typeof(LayerFixtures.ApplicationLike.SimilarSegmentType), true)]
    [InlineData("Backend.Application", typeof(Backend.Modules.CrmX.ArchOnion04OutsideModule), false)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.Infrastructure.Store), false)]
    [InlineData("Backend.Infrastructure", typeof(LayerFixtures.UnlayeredType), true)]
    [InlineData("Backend.Core", typeof(LayerFixtures.Domain.Rule), false)]
    [InlineData("Backend.Core", typeof(LayerFixtures.UnlayeredType), true)]
    [InlineData("Backend.Core", typeof(LayerFixtures.UnlayeredType.Nested), true)]
    [InlineData("Backend.Api", typeof(LayerFixtures.UnlayeredType), false)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Api.Endpoint), false)]
    [InlineData("Backend.Api", typeof(LayerFixtures.Infrastructure.Store), true)]
    public void LayerDetectorChecksExactSegments(string assemblyName, Type fixture, bool expectedViolation)
    {
        var actual = FindLayerViolations(fixture.Assembly, assemblyName);
        Assert.Equal(expectedViolation, actual.Contains(fixture.FullName!));
        Assert.DoesNotContain(actual, name => name.Contains('<'));
    }

    private static HashSet<string> FindDataAccessConsumers(Assembly assembly)
    {
        using var module = ArchRules.ReadModule(assembly);
        return module.GetTypes()
            .Where(IsInScope)
            .Where(type => ArchRules.TypeReferences(type).Values.Any(IsDataAccessReference))
            .Select(type => ArchRules.DisplayName(SourceType(type)))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static HashSet<string> FindLayerViolations(Assembly assembly, string assemblyName)
    {
        var requiredSegment = assemblyName switch
        {
            "Backend.Application" => "Application",
            "Backend.Infrastructure" => "Infrastructure",
            "Backend.Core" => "Domain",
            "Backend.Api" => "Api",
            _ => throw new ArgumentOutOfRangeException(nameof(assemblyName), assemblyName, "Unknown backend layer."),
        };

        using var module = ArchRules.ReadModule(assembly);
        return module.GetTypes()
            .Where(type => IsInScope(type) && !IsCompilerGenerated(type))
            .Where(type =>
            {
                var segments = ArchRules.NamespaceOf(type).Split('.');
                return (requiredSegment != "Api" && !segments.Contains(requiredSegment, StringComparer.Ordinal))
                    || segments.Any(segment => segment != requiredSegment && LayerSegments.Contains(segment, StringComparer.Ordinal));
            })
            .Select(ArchRules.DisplayName)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsInScope(TypeDefinition type)
        => ModuleNamespaces.Any(root => IsSameOrChildNamespace(ArchRules.NamespaceOf(type), root));

    private static bool IsDataAccessReference(TypeReference reference)
    {
        var targetNamespace = ArchRules.NamespaceOf(reference);
        return reference.FullName is "Backend.Data.IAppDbContext" or "Backend.Data.AppDbContext"
            || IsSameOrChildNamespace(targetNamespace, "Microsoft.EntityFrameworkCore")
            || IsSameOrChildNamespace(targetNamespace, "Microsoft.AspNetCore");
    }

    private static bool IsSameOrChildNamespace(string name, string root)
        => name == root || name.StartsWith(root + ".", StringComparison.Ordinal);

    private static bool IsCompilerGenerated(TypeDefinition type)
        => type.Name.StartsWith('<') || type.CustomAttributes.Any(attribute =>
            attribute.AttributeType.FullName == typeof(CompilerGeneratedAttribute).FullName);

    private static TypeDefinition SourceType(TypeDefinition type)
    {
        // An async lambda can generate a state machine nested inside a display class.
        while (type.DeclaringType is TypeDefinition enclosing && IsCompilerGenerated(type))
            type = enclosing;
        return type;
    }

    private static void AssertMatchesAllowlist(string fileName, IEnumerable<string> actual)
    {
        var expected = File.ReadAllLines(FindAllowlist(fileName)).Select((line, index) =>
        {
            var parts = line.Split('|');
            Assert.True(parts.Length == 2 && parts.All(part => !string.IsNullOrWhiteSpace(part)),
                $"{fileName}, line {index + 1}: expected 'TypeFullName | reason'.");
            return parts[0].Trim();
        }).ToArray();
        Assert.Equal(expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), expected);

        var actualTypes = actual.ToHashSet(StringComparer.Ordinal);
        var unexpected = actualTypes.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var missing = expected.Except(actualTypes, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(unexpected.Length == 0 && missing.Length == 0,
            $"{fileName}\nUnexpected: [{string.Join(", ", unexpected)}]\nMissing: [{string.Join(", ", missing)}]");
    }

    private static string FindAllowlist(string fileName)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "docs", "arch", "arch-onion-04", fileName);
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException(fileName);
    }
}
