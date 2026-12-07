using System.Reflection;
using System.Xml.Linq;
using Backend.Data;
using Backend.Modules.NewsSite;
using Fixture.Modules;
using Fixture.Modules.Alpha;
using Fixture.Modules.Crm.Opportunities.Application;
using Fixture.Modules.PageMessage.Application;
using NetArchTest.Rules;
using ProjectLayerFixture;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class ProjectLayerTests
{
    private const string Core = "src/Backend.Core/Backend.Core.csproj";
    private const string Application = "src/Backend.Application/Backend.Application.csproj";
    private const string Infrastructure = "src/Backend.Infrastructure/Backend.Infrastructure.csproj";
    private const string Api = "src/Backend.Api/Backend.Api.csproj";
    private const string EntityFrameworkCore = "Microsoft.EntityFrameworkCore";
    private const string ConcreteContext = "Backend.Data.AppDbContext";

    private static readonly string[] ForbiddenNamespaces =
    [
        "System.Net.Http",
        "Microsoft.AspNetCore.Mvc",
        "Microsoft.AspNetCore.Http",
        "Microsoft.Data.Sqlite",
    ];

    private static readonly Dictionary<string, string[]> ExpectedProjectReferences = new()
    {
        [Core] = [],
        [Application] = [Core],
        [Infrastructure] = [Application, Core],
        [Api] = [Application, Infrastructure, Core],
    };

    [Fact]
    public void ProductionProjectReferencesMatchLayerGraph()
    {
        var root = FindRepoRoot();
        var violations = ExpectedProjectReferences.Keys.SelectMany(path =>
            ProjectReferenceViolations(root, path, XDocument.Load(Path.Combine(root, path)))).ToArray();

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ProjectReferenceDetectorReportsMissingAndUnexpectedEdges()
    {
        var project = XDocument.Parse("""
            <Project>
              <ItemGroup>
                <ProjectReference Include="..\Backend.Api\Backend.Api.csproj" />
                <ProjectReference Include="../Backend.Core/../Backend.Core/Backend.Core.csproj" />
              </ItemGroup>
            </Project>
            """);

        Assert.Equal(
            [$"Unexpected ProjectReference: {Infrastructure} -> {Api}",
             $"Missing ProjectReference: {Infrastructure} -> {Application}"],
            ProjectReferenceViolations(FindRepoRoot(), Infrastructure, project));
    }

    [Theory]
    [InlineData(Core)]
    [InlineData(Application)]
    public void InnerProjectPackagesAndFrameworkRespectLayer(string path)
    {
        var project = XDocument.Load(Path.Combine(FindRepoRoot(), path));
        var violations = PackageAndFrameworkViolations(path, project).ToArray();

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData(Core, "Microsoft.EntityFrameworkCore;Microsoft.AspNetCore.Mvc;Unexpected.Package", "Microsoft.Extensions.Identity.Stores")]
    [InlineData(Application, "Vendor.Sqlite;Vendor.Design;Microsoft.Data.Sqlite;Microsoft.AspNetCore.Mvc",
        "Microsoft.EntityFrameworkCore;Microsoft.EntityFrameworkCore.Relational;Microsoft.Extensions.Options")]
    public void PackageAndFrameworkDetectorReportsForbiddenReferences(string path, string forbidden, string allowed)
    {
        var project = XDocument.Parse($"""
            <Project>
              <ItemGroup>
                <PackageReference Include="{forbidden};{allowed}" />
                <FrameworkReference Include="Microsoft.AspNetCore.App" />
              </ItemGroup>
            </Project>
            """);
        var expected = forbidden.Split(';').Select(name => $"{path}: forbidden PackageReference {name}")
            .Append($"{path}: forbidden FrameworkReference Microsoft.AspNetCore.App");

        Assert.Equal(expected, PackageAndFrameworkViolations(path, project));
    }

    [Fact]
    public void PackageDetectorRejectsSqliteProviderInApplication()
    {
        var project = XDocument.Parse("""
            <Project><ItemGroup>
              <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" />
            </ItemGroup></Project>
            """);

        Assert.Contains($"{Application}: forbidden PackageReference Microsoft.EntityFrameworkCore.Sqlite",
            DatabaseProviderViolations(Application, project));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InnerAssemblyTypesRespectLayer(bool isCore)
    {
        var assembly = isCore ? typeof(ApplicationUser).Assembly : typeof(IAppDbContext).Assembly;
        Assert.Equal(isCore ? "Backend.Core" : "Backend.Application", assembly.GetName().Name);
        var violations = TypeDependencyViolations(assembly, isCore).ToArray();

        Assert.True(violations.Length == 0,
            $"{assembly.GetName().Name}:{Environment.NewLine}{string.Join(Environment.NewLine, violations)}");
    }

    [Theory]
    [InlineData(typeof(BadUseCase), "System.Net.Http.HttpClient")]
    [InlineData(typeof(BadController), "Microsoft.AspNetCore.Mvc.ControllerBase")]
    [InlineData(typeof(WebRequestConsumer), "Microsoft.AspNetCore.Http.HttpContext")]
    [InlineData(typeof(SqliteConsumer), SqliteConsumer.Dependency)]
    [InlineData(typeof(BadPort), ConcreteContext)]
    public void TypeDependencyDetectorReportsForbiddenDependencies(Type consumer, string dependency)
    {
        foreach (var isCore in new[] { true, false })
            Assert.Contains($"{consumer.FullName} -> {dependency}", TypeDependencyViolations(consumer.Assembly, isCore));
    }

    [Fact]
    public void TypeDependencyDetectorAllowsEfCoreOnlyInApplication()
    {
        var assembly = typeof(ArchFixtureMarker).Assembly;
        var edge = $"{typeof(EfCoreConsumer).FullName} -> {EntityFrameworkCore}.DbContext";

        Assert.Contains(edge, TypeDependencyViolations(assembly, isCore: true));
        Assert.DoesNotContain(edge, TypeDependencyViolations(assembly, isCore: false));
    }

    [Fact]
    public void ProductionProjectsOnlyUsePostgresProviderInInfrastructure()
    {
        var root = FindRepoRoot();
        var violations = ExpectedProjectReferences.Keys.SelectMany(path =>
            DatabaseProviderViolations(path, XDocument.Load(Path.Combine(root, path)))).ToArray();

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData(typeof(ApplicationUser))]
    [InlineData(typeof(IAppDbContext))]
    [InlineData(typeof(AppDbContext))]
    [InlineData(typeof(NewsPublicController))]
    public void ProductionAssemblyTypesDoNotDependOnSqlite(Type marker)
    {
        var result = Types.InAssembly(marker.Assembly).Should()
            .NotHaveDependencyOnAny("Microsoft.Data.Sqlite", "Microsoft.EntityFrameworkCore.Sqlite")
            .GetResult();

        Assert.True(result.IsSuccessful, string.Join(Environment.NewLine, result.FailingTypeNames ?? []));
    }

    private static IEnumerable<string> DatabaseProviderViolations(string path, XDocument project)
        => ReferenceIncludes(project, "PackageReference")
            .Where(name => name.StartsWith("Microsoft.Data.Sqlite", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.EntityFrameworkCore.Sqlite", StringComparison.OrdinalIgnoreCase)
                || (path != Infrastructure && name.StartsWith("Npgsql", StringComparison.OrdinalIgnoreCase)))
            .Select(name => $"{path}: forbidden PackageReference {name}");

    private static IEnumerable<string> ProjectReferenceViolations(string root, string path, XDocument project)
    {
        var projectDirectory = Path.GetDirectoryName(Path.Combine(root, path))!;
        var actual = ReferenceIncludes(project, "ProjectReference")
            .Select(reference => Path.GetFullPath(reference.Replace('\\', '/'), projectDirectory))
            .Select(fullPath => Path.GetRelativePath(root, fullPath).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);
        var expected = ExpectedProjectReferences[path];

        return actual.Except(expected, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(reference => $"Unexpected ProjectReference: {path} -> {reference}")
            .Concat(expected.Except(actual, StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(reference => $"Missing ProjectReference: {path} -> {reference}"));
    }

    private static IEnumerable<string> PackageAndFrameworkViolations(string path, XDocument project)
    {
        var packages = ReferenceIncludes(project, "PackageReference")
            .Where(name => path == Core
                ? !name.Equals("Microsoft.Extensions.Identity.Stores", StringComparison.OrdinalIgnoreCase)
                : name.EndsWith(".Sqlite", StringComparison.OrdinalIgnoreCase)
                  || name.EndsWith(".Design", StringComparison.OrdinalIgnoreCase)
                  || name.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase));
        var frameworks = ReferenceIncludes(project, "FrameworkReference")
            .Where(name => name.Equals("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase));

        return packages.Select(name => $"{path}: forbidden PackageReference {name}")
            .Concat(frameworks.Select(name => $"{path}: forbidden FrameworkReference {name}"));
    }

    private static IEnumerable<string> ReferenceIncludes(XDocument project, string itemName)
        => project.Descendants().Where(element => element.Name.LocalName == itemName)
            .SelectMany(element => ((string?)element.Attribute("Include") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static IEnumerable<string> TypeDependencyViolations(Assembly assembly, bool isCore)
    {
        var forbiddenNamespaces = isCore ? ForbiddenNamespaces.Append(EntityFrameworkCore) : ForbiddenNamespaces;
        using var module = ArchRules.ReadModule(assembly);
        foreach (var type in module.GetTypes())
        {
            foreach (var name in ArchRules.TypeReferences(type).Keys)
            {
                if (name == ConcreteContext || name.StartsWith(ConcreteContext + "/", StringComparison.Ordinal)
                    || forbiddenNamespaces.Any(ns => name.StartsWith(ns + ".", StringComparison.Ordinal)))
                {
                    yield return $"{type.FullName} -> {name}";
                }
            }
        }
    }

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutomationVNI.slnx")))
                return directory.FullName;
        }

        throw new FileNotFoundException("Could not find AutomationVNI.slnx in the repository root.");
    }
}
