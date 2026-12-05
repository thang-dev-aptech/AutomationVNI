using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NetArchTest.Rules;

namespace Backend.Tests.Architecture;

/// <summary>
/// Bộ dò ranh giới dùng chung cho production và ArchFixture.
/// Luật tầng phân loại theo namespace của type ngoài cùng đọc từ metadata (Cecil), không theo tiền tố FullName.
/// </summary>
public static class ArchRules
{
    public static readonly string[] ControllerDbContextExceptions =
        ["Dashboard", "NewsSite", "PageMetrics"];

    public readonly record struct ModulePair(string From, string To)
    {
        public override string ToString() => $"{From}→{To}";
    }

    public sealed record PairCheck(bool Passed, string Message);

    public readonly record struct LayerViolation(string SourceType, string TargetType);

    public static readonly IReadOnlyDictionary<LayerViolation, string> OnionLayerAllowlist =
        new Dictionary<LayerViolation, string>();

    private static readonly string[] Layers = ["Domain", "Application", "Infrastructure"];

    /// <summary>Namespace framework mà Domain/Application không được phụ thuộc (gồm namespace con).</summary>
    private static readonly string[] ForbiddenFrameworkNamespaces =
        ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "System.Net.Http", "Backend.Data"];

    /// <summary>Luật cấm giữa module: tầng của module nguồn không được tham chiếu module đích (namespace con tính luôn).</summary>
    private static readonly (string FromModule, string FromLayer, string ToModule)[] ForbiddenModuleDependencies =
        [("PageMessage", "Application", "Crm")];

    private readonly record struct LayerPosition(string Module, string Layer);

    private sealed record LayerHit(
        LayerViolation Violation, string SourceName, string SourceNamespace, string TargetNamespace);

    public static IReadOnlyList<LayerViolation> OnionLayerViolations(Assembly assembly, string rootNamespace)
        => OnionLayerViolations(assembly, rootNamespace, OnionLayerAllowlist);

    public static IReadOnlyList<LayerViolation> OnionLayerViolations(
        Assembly assembly, string rootNamespace, IReadOnlyDictionary<LayerViolation, string> allowlist)
        => DetectLayerHits(assembly, rootNamespace, allowlist).Select(hit => hit.Violation).ToList();

    private static List<LayerHit> DetectLayerHits(
        Assembly assembly, string rootNamespace, IReadOnlyDictionary<LayerViolation, string> allowlist)
    {
        if (allowlist.Values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Waiver reasons must not be blank.", nameof(allowlist));
        // So khớp waiver theo đúng cặp (Ordinal), không dùng comparer của dictionary truyền vào.
        var waivers = new HashSet<LayerViolation>(allowlist.Keys);

        using var module = ReadModule(assembly);
        var hits = new Dictionary<LayerViolation, LayerHit>();
        foreach (var type in module.GetTypes())
        {
            var sourceNamespace = NamespaceOf(type);
            if (LayerOf(sourceNamespace, rootNamespace) is not { } source || source.Layer == "Infrastructure")
                continue;
            var sourceName = DisplayName(type);
            foreach (var reference in TypeReferences(type).Values)
            {
                var targetNamespace = NamespaceOf(reference);
                if (!IsForbidden(source, targetNamespace, rootNamespace))
                    continue;
                var violation = new LayerViolation(sourceName, DisplayName(reference));
                if (!waivers.Contains(violation))
                    hits.TryAdd(violation, new LayerHit(violation, type.Name, sourceNamespace, targetNamespace));
            }
        }

        return hits.Values
            .OrderBy(hit => hit.Violation.SourceType, StringComparer.Ordinal)
            .ThenBy(hit => hit.Violation.TargetType, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsForbidden(LayerPosition source, string targetNamespace, string rootNamespace)
    {
        if (IsForbiddenFramework(targetNamespace))
            return true;
        if (LayerOf(targetNamespace, rootNamespace) is { } target)
        {
            if (source.Layer == "Domain" && target.Layer is "Application" or "Infrastructure")
                return true;
            if (source.Layer == "Application" && target.Layer == "Infrastructure")
                return true;
        }

        return ForbiddenModuleDependencies.Any(rule =>
            rule.FromModule == source.Module
            && rule.FromLayer == source.Layer
            && IsSameOrChildNamespace(targetNamespace, rootNamespace + "." + rule.ToModule));
    }

    /// <summary>Vị trí module/tầng của một namespace: tầng là segment tầng đầu tiên sau segment module.</summary>
    private static LayerPosition? LayerOf(string namespaceName, string rootNamespace)
    {
        var prefix = rootNamespace + ".";
        if (!namespaceName.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var parts = namespaceName[prefix.Length..].Split('.');
        if (parts.Length < 2)
            return null;
        var layerIndex = Array.FindIndex(parts, 1, part => Layers.Contains(part, StringComparer.Ordinal));
        return layerIndex < 0 ? null : new LayerPosition(parts[0], parts[layerIndex]);
    }

    internal static bool IsForbiddenFramework(string namespaceName)
        => ForbiddenFrameworkNamespaces.Any(parent => IsSameOrChildNamespace(namespaceName, parent));

    /// <summary>Tên hiển thị của type: type lồng nối bằng '+' (quy ước CLR) để không trùng với type trong namespace con.</summary>
    internal static string DisplayName(TypeReference type) => type.FullName.Replace('/', '+');

    /// <summary>Namespace của type ngoài cùng (type lồng mang namespace rỗng trong metadata).</summary>
    internal static string NamespaceOf(TypeReference type)
    {
        while (type.DeclaringType is not null)
            type = type.DeclaringType;
        return type.Namespace;
    }

    private static bool IsSameOrChildNamespace(string namespaceName, string parent)
        => namespaceName == parent || namespaceName.StartsWith(parent + ".", StringComparison.Ordinal);

    internal static ModuleDefinition ReadModule(Assembly assembly)
    {
        var resolver = new DefaultAssemblyResolver();
        foreach (var directory in new[]
                 {
                     Path.GetDirectoryName(assembly.Location),
                     Path.GetDirectoryName(typeof(object).Assembly.Location),
                     // Shared framework ASP.NET Core nếu nạp được; không bắt buộc với assembly không dùng nó.
                     Type.GetType("Microsoft.AspNetCore.Mvc.ControllerBase, Microsoft.AspNetCore.Mvc.Core", false)
                         is { } controller ? Path.GetDirectoryName(controller.Assembly.Location) : null,
                 }.OfType<string>().Distinct(StringComparer.Ordinal))
            resolver.AddSearchDirectory(directory);
        return ModuleDefinition.ReadModule(
            assembly.Location,
            new ReaderParameters { ReadingMode = ReadingMode.Deferred, AssemblyResolver = resolver });
    }

    public static IReadOnlyList<string> ControllersUsingAppDbContext(
        Assembly assembly,
        string rootNamespace,
        IReadOnlySet<string> allowedModules)
    {
        var result = Types.InAssembly(assembly)
            .That()
            .ResideInNamespaceStartingWith(rootNamespace + ".")
            .And()
            .Inherit(typeof(ControllerBase))
            .Should()
            .NotHaveDependencyOnAny("Backend.Data.AppDbContext", "Backend.Data.IAppDbContext")
            .GetResult();

        if (result.IsSuccessful)
            return [];

        return result.FailingTypeNames
            .Where(name => !allowedModules.Contains(ModuleOf(name, rootNamespace)))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlySet<ModulePair> ModulePairs(IEnumerable<Assembly> assemblies, string rootNamespace)
        => assemblies.SelectMany(assembly => ModulePairs(assembly, rootNamespace)).ToHashSet();

    public static IReadOnlySet<ModulePair> ModulePairs(Assembly assembly, string rootNamespace)
    {
        using var module = ReadModule(assembly);

        var pairs = new HashSet<ModulePair>();
        foreach (var type in module.GetTypes())
        {
            var from = ModuleOf(type.FullName, rootNamespace);
            if (from.Length == 0)
                continue;
            foreach (var name in TypeReferences(type).Keys)
            {
                var to = ModuleOf(name, rootNamespace);
                if (to.Length == 0 || to == from)
                    continue;
                pairs.Add(new ModulePair(from, to));
            }
        }

        return pairs;
    }

    public static int TypeCount(Assembly assembly, string rootNamespace)
    {
        using var module = ReadModule(assembly);
        return module.GetTypes().Count(type => ModuleOf(type.FullName, rootNamespace).Length > 0);
    }

    /// <summary>Mọi type được tham chiếu, khoá theo FullName (dạng Cecil, type lồng dùng '/').</summary>
    internal static Dictionary<string, TypeReference> TypeReferences(TypeDefinition type)
    {
        var found = new Dictionary<string, TypeReference>(StringComparer.Ordinal);
        Collect(type.BaseType, found);
        CollectAttributes(type, found);
        CollectGenericParameters(type.GenericParameters, found);
        foreach (var iface in type.Interfaces)
        {
            Collect(iface.InterfaceType, found);
            CollectAttributes(iface, found);
        }

        foreach (var field in type.Fields)
        {
            Collect(field.FieldType, found);
            CollectAttributes(field, found);
        }

        foreach (var property in type.Properties)
        {
            Collect(property.PropertyType, found);
            CollectAttributes(property, found);
        }

        foreach (var evt in type.Events)
        {
            Collect(evt.EventType, found);
            CollectAttributes(evt, found);
        }

        foreach (var method in type.Methods)
            CollectMethod(method, found);

        return found;
    }

    private static void CollectMethod(MethodDefinition method, Dictionary<string, TypeReference> found)
    {
        Collect(method.ReturnType, found);
        CollectAttributes(method, found);
        CollectAttributes(method.MethodReturnType, found);
        CollectGenericParameters(method.GenericParameters, found);
        foreach (var parameter in method.Parameters)
        {
            Collect(parameter.ParameterType, found);
            CollectAttributes(parameter, found);
        }

        if (!method.HasBody)
            return;

        foreach (var variable in method.Body.Variables)
            Collect(variable.VariableType, found);
        foreach (var handler in method.Body.ExceptionHandlers)
            Collect(handler.CatchType, found);
        foreach (var instruction in method.Body.Instructions)
        {
            switch (instruction.Operand)
            {
                case TypeReference typeReference:
                    Collect(typeReference, found);
                    break;
                case MethodReference called:
                    Collect(called.DeclaringType, found);
                    CollectSignature(called, found);
                    if (called is GenericInstanceMethod genericCall)
                    {
                        foreach (var argument in genericCall.GenericArguments)
                            Collect(argument, found);
                    }

                    break;
                case FieldReference field:
                    Collect(field.DeclaringType, found);
                    Collect(field.FieldType, found);
                    break;
                case CallSite site:
                    CollectSignature(site, found);
                    break;
                case VariableDefinition variable:
                    Collect(variable.VariableType, found);
                    break;
                case ParameterDefinition parameter:
                    Collect(parameter.ParameterType, found);
                    break;
            }
        }
    }

    private static void CollectSignature(IMethodSignature signature, Dictionary<string, TypeReference> found)
    {
        Collect(signature.ReturnType, found);
        foreach (var parameter in signature.Parameters)
            Collect(parameter.ParameterType, found);
    }

    private static void CollectGenericParameters(
        IEnumerable<GenericParameter> parameters, Dictionary<string, TypeReference> found)
    {
        foreach (var parameter in parameters)
        {
            CollectAttributes(parameter, found);
            foreach (var constraint in parameter.Constraints)
                Collect(constraint.ConstraintType, found);
        }
    }

    private static void CollectAttributes(Mono.Cecil.ICustomAttributeProvider provider, Dictionary<string, TypeReference> found)
    {
        if (!provider.HasCustomAttributes)
            return;
        foreach (var attribute in provider.CustomAttributes)
        {
            Collect(attribute.AttributeType, found);
            foreach (var argument in attribute.ConstructorArguments)
                CollectAttributeArgument(argument, found);
            foreach (var named in attribute.Fields)
                CollectAttributeArgument(named.Argument, found);
            foreach (var named in attribute.Properties)
                CollectAttributeArgument(named.Argument, found);
        }
    }

    private static void CollectAttributeArgument(CustomAttributeArgument argument, Dictionary<string, TypeReference> found)
    {
        Collect(argument.Type, found);
        switch (argument.Value)
        {
            case TypeReference typeReference:
                Collect(typeReference, found);
                break;
            case CustomAttributeArgument boxed:
                CollectAttributeArgument(boxed, found);
                break;
            case CustomAttributeArgument[] items:
                foreach (var item in items)
                    CollectAttributeArgument(item, found);
                break;
        }
    }

    private static void Collect(TypeReference? type, Dictionary<string, TypeReference> found)
    {
        switch (type)
        {
            case null:
            case GenericParameter:
                return;
            case GenericInstanceType generic:
                Collect(generic.ElementType, found);
                foreach (var argument in generic.GenericArguments)
                    Collect(argument, found);
                return;
            case FunctionPointerType pointer:
                CollectSignature(pointer, found);
                return;
            case TypeSpecification specification:
                // Mảng, ref, pointer, pinned, sentinel, modifier: lấy kiểu phần tử.
                if (specification is IModifierType modifier)
                    Collect(modifier.ModifierType, found);
                Collect(specification.ElementType, found);
                return;
        }

        if (!string.IsNullOrEmpty(type.FullName))
            found.TryAdd(type.FullName, type);
    }

    public static PairCheck CheckPairs(
        IReadOnlyCollection<ModulePair> actual,
        IReadOnlySet<string> baseline)
    {
        var extras = actual
            .Select(pair => pair.ToString())
            .Where(pair => !baseline.Contains(pair))
            .OrderBy(pair => pair, StringComparer.Ordinal)
            .ToList();
        if (extras.Count == 0)
            return new PairCheck(true, "");
        return new PairCheck(false, string.Join(Environment.NewLine, extras));
    }

    public static readonly string[] PageMessageApplicationForbidden =
    [
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore",
        "System.Net.Http",
        "Backend.Data",
        "Backend.Modules.Crm",
    ];

    /// <summary>Số type (kể cả type lồng) có namespace metadata bằng hoặc là con của namespace đã cho.</summary>
    public static int TypeCountInNamespace(Assembly assembly, string namespaceName)
    {
        using var module = ReadModule(assembly);
        return module.GetTypes().Count(type => IsSameOrChildNamespace(NamespaceOf(type), namespaceName));
    }

    /// <summary>
    /// Adapter lọc kết quả của bộ dò chung theo namespace nguồn và namespace đích, không phải bộ luật riêng.
    /// </summary>
    public static IReadOnlyList<string> ApplicationLayerViolations(
        Assembly assembly,
        string applicationNamespace,
        IReadOnlyList<string> forbiddenPrefixes)
    {
        var segments = applicationNamespace.Split('.');
        var modulesIndex = Array.IndexOf(segments, "Modules");
        if (modulesIndex < 0)
            throw new ArgumentException("Namespace must contain a Modules segment.", nameof(applicationNamespace));

        var root = string.Join(".", segments.Take(modulesIndex + 1));
        return DetectLayerHits(assembly, root, OnionLayerAllowlist)
            .Where(hit => IsSameOrChildNamespace(hit.SourceNamespace, applicationNamespace)
                && forbiddenPrefixes.Any(prefix => IsSameOrChildNamespace(hit.TargetNamespace, prefix)))
            .Select(hit => hit.SourceName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    public static string ModuleOf(string fullName, string rootNamespace)
    {
        var prefix = rootNamespace + ".";
        var name = fullName.Replace('/', '.');
        if (!name.StartsWith(prefix, StringComparison.Ordinal))
            return "";
        var rest = name[prefix.Length..];
        var dot = rest.IndexOf('.');
        return dot < 0 ? rest : rest[..dot];
    }
}
