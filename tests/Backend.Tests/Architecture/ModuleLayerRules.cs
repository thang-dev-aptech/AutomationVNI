using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil;
using Xunit;

namespace Backend.Tests.Architecture;

internal static class ModuleLayerRules
{
    private static readonly string[] LayerSegments = ["Domain", "Application", "Infrastructure", "Api"];

    internal static void AssertApplicationDataAccessMatchesAllowlist(string phase, IReadOnlyList<string> moduleNamespaces)
    {
        var assembly = ProductionAssemblies.All.Single(assembly => assembly.GetName().Name == "Backend.Application");
        AssertMatchesAllowlist(phase, "application-data-access-allowlist.txt", FindDataAccessConsumers(assembly, moduleNamespaces));
    }

    internal static void AssertProductionLayerSegmentsMatchAllowlist(string phase, IReadOnlyList<string> moduleNamespaces)
    {
        var actual = ProductionAssemblies.All.SelectMany(assembly =>
            FindLayerViolations(assembly, assembly.GetName().Name!, moduleNamespaces));
        AssertMatchesAllowlist(phase, "layer-segment-allowlist.txt", actual);
    }

    internal static HashSet<string> FindDataAccessConsumers(
        Assembly assembly, IReadOnlyList<string> moduleNamespaces)
    {
        using var module = ArchRules.ReadModule(assembly);
        return module.GetTypes()
            .Where(type => IsInScope(type, moduleNamespaces))
            .Where(type => ArchRules.TypeReferences(type).Values.Any(IsDataAccessReference))
            .Select(type => ArchRules.DisplayName(SourceType(type)))
            .ToHashSet(StringComparer.Ordinal);
    }

    internal static HashSet<string> FindLayerViolations(
        Assembly assembly, string assemblyName, IReadOnlyList<string> moduleNamespaces)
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
            .Where(type => IsInScope(type, moduleNamespaces) && !IsCompilerGenerated(type))
            .Where(type =>
            {
                var segments = ArchRules.NamespaceOf(type).Split('.');
                return (requiredSegment != "Api" && !segments.Contains(requiredSegment, StringComparer.Ordinal))
                    || segments.Any(segment => segment != requiredSegment && LayerSegments.Contains(segment, StringComparer.Ordinal));
            })
            .Select(ArchRules.DisplayName)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsInScope(TypeDefinition type, IReadOnlyList<string> moduleNamespaces)
        => moduleNamespaces.Any(root => IsSameOrChildNamespace(ArchRules.NamespaceOf(type), root));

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

    private static void AssertMatchesAllowlist(string phase, string fileName, IEnumerable<string> actual)
    {
        var allowlist = Path.Combine("docs", "arch", phase, fileName);
        var expected = File.ReadAllLines(FindAllowlist(allowlist)).Select((line, index) =>
        {
            var parts = line.Split('|');
            Assert.True(parts.Length == 2 && parts.All(part => !string.IsNullOrWhiteSpace(part)),
                $"{allowlist}, line {index + 1}: expected 'TypeFullName | reason'.");
            return parts[0].Trim();
        }).ToArray();
        Assert.Equal(expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), expected);

        var actualTypes = actual.ToHashSet(StringComparer.Ordinal);
        var unexpected = actualTypes.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var missing = expected.Except(actualTypes, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(unexpected.Length == 0 && missing.Length == 0,
            $"{allowlist}\nUnexpected: [{string.Join(", ", unexpected)}]\nMissing: [{string.Join(", ", missing)}]");
    }

    private static string FindAllowlist(string allowlist)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, allowlist);
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException(allowlist);
    }
}
