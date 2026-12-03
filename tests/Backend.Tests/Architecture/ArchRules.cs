using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NetArchTest.Rules;

namespace Backend.Tests.Architecture;

/// <summary>
/// Bộ dò ranh giới dùng chung cho production và ArchFixture.
/// Phân loại theo segment đầu tiên sau namespace gốc.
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

    public static IReadOnlyList<LayerViolation> OnionLayerViolations(Assembly assembly, string rootNamespace)
        => OnionLayerViolations(assembly, rootNamespace, OnionLayerAllowlist);

    public static IReadOnlyList<LayerViolation> OnionLayerViolations(
        Assembly assembly, string rootNamespace, IReadOnlyDictionary<LayerViolation, string> allowlist)
    {
        if (allowlist.Values.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Waiver reasons must not be blank.", nameof(allowlist));

        using var module = ModuleDefinition.ReadModule(
            assembly.Location,
            new ReaderParameters { ReadingMode = ReadingMode.Deferred });
        var hits = new HashSet<LayerViolation>();
        foreach (var type in module.GetTypes())
        {
            var source = type.FullName.Replace('/', '.');
            var prefix = rootNamespace + ".";
            var outerType = type;
            while (outerType.DeclaringType is not null)
                outerType = outerType.DeclaringType;
            var sourceNamespace = outerType.Namespace;
            if (!sourceNamespace.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var parts = sourceNamespace[prefix.Length..].Split('.');
            var layerIndex = Array.FindIndex(parts, 1, part => part is "Domain" or "Application" or "Infrastructure");
            if (layerIndex < 0 || parts[layerIndex] == "Infrastructure")
                continue;
            var layer = parts[layerIndex];
            foreach (var reference in TypeReferences(type))
            {
                var target = reference.Replace('/', '.');
                var forbidden = MatchesPrefix(target, "Microsoft.EntityFrameworkCore")
                    || MatchesPrefix(target, "Microsoft.AspNetCore")
                    || MatchesPrefix(target, "System.Net.Http")
                    || MatchesPrefix(target, "Backend.Data");
                var outerTarget = reference.Split('/')[0];
                var lastDot = outerTarget.LastIndexOf('.');
                var targetNamespace = lastDot < 0 ? "" : outerTarget[..lastDot];
                var targetParts = targetNamespace.StartsWith(prefix, StringComparison.Ordinal)
                    ? targetNamespace[prefix.Length..].Split('.') : [];
                var targetLayer = targetParts.Length > 1
                    ? Array.FindIndex(targetParts, 1, part => part is "Domain" or "Application" or "Infrastructure") : -1;
                if (targetLayer >= 1)
                {
                    forbidden |= layer == "Domain" && targetParts[targetLayer] is "Application" or "Infrastructure";
                    forbidden |= layer == "Application" && targetParts[targetLayer] == "Infrastructure";
                }
                if (parts[0] == "PageMessage" && layer == "Application")
                    forbidden |= targetNamespace == prefix + "Crm"
                        || targetNamespace.StartsWith(prefix + "Crm.", StringComparison.Ordinal);
                var hit = new LayerViolation(source, target);
                if (forbidden && !allowlist.ContainsKey(hit))
                    hits.Add(hit);
            }
        }
        return hits.OrderBy(hit => hit.SourceType, StringComparer.Ordinal)
            .ThenBy(hit => hit.TargetType, StringComparer.Ordinal).ToList();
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
            .NotHaveDependencyOn("Backend.Data.AppDbContext")
            .GetResult();

        if (result.IsSuccessful)
            return [];

        return result.FailingTypeNames
            .Where(name => !allowedModules.Contains(ModuleOf(name, rootNamespace)))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    public static IReadOnlySet<ModulePair> ModulePairs(Assembly assembly, string rootNamespace)
    {
        using var module = ModuleDefinition.ReadModule(
            assembly.Location,
            new ReaderParameters { ReadingMode = ReadingMode.Deferred });

        var pairs = new HashSet<ModulePair>();
        foreach (var type in module.GetTypes())
        {
            var from = ModuleOf(type.FullName, rootNamespace);
            if (from.Length == 0)
                continue;
            foreach (var reference in TypeReferences(type))
            {
                var to = ModuleOf(reference, rootNamespace);
                if (to.Length == 0 || to == from)
                    continue;
                pairs.Add(new ModulePair(from, to));
            }
        }

        return pairs;
    }

    public static int TypeCount(Assembly assembly, string rootNamespace)
    {
        using var module = ModuleDefinition.ReadModule(
            assembly.Location,
            new ReaderParameters { ReadingMode = ReadingMode.Deferred });
        return module.GetTypes().Count(type => ModuleOf(type.FullName, rootNamespace).Length > 0);
    }

    private static IEnumerable<string> TypeReferences(TypeDefinition type)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        Collect(type.BaseType, found);
        if (type.HasInterfaces)
        {
            foreach (var iface in type.Interfaces)
                Collect(iface.InterfaceType, found);
        }

        if (type.HasFields)
        {
            foreach (var field in type.Fields)
                Collect(field.FieldType, found);
        }

        if (type.HasProperties)
        {
            foreach (var property in type.Properties)
                Collect(property.PropertyType, found);
        }

        if (type.HasEvents)
        {
            foreach (var evt in type.Events)
                Collect(evt.EventType, found);
        }

        if (type.HasCustomAttributes)
            CollectAttributes(type.CustomAttributes, found);

        CollectConstraints(type.GenericParameters, found);

        if (type.HasMethods)
        {
            foreach (var method in type.Methods)
                CollectMethod(method, found);
        }

        return found;
    }

    private static void CollectMethod(MethodDefinition method, HashSet<string> found)
    {
        Collect(method.ReturnType, found);
        if (method.HasParameters)
        {
            foreach (var parameter in method.Parameters)
                Collect(parameter.ParameterType, found);
        }

        if (method.HasCustomAttributes)
            CollectAttributes(method.CustomAttributes, found);
        CollectConstraints(method.GenericParameters, found);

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
                case MemberReference member:
                    Collect(member.DeclaringType, found);
                    if (member is MethodReference called)
                    {
                        Collect(called.ReturnType, found);
                        foreach (var parameter in called.Parameters)
                            Collect(parameter.ParameterType, found);
                        if (called is GenericInstanceMethod genericCall)
                            foreach (var argument in genericCall.GenericArguments)
                                Collect(argument, found);
                    }
                    else if (member is FieldReference field)
                    {
                        Collect(field.FieldType, found);
                    }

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

    private static void CollectConstraints(IEnumerable<GenericParameter> parameters, HashSet<string> found)
    {
        foreach (var parameter in parameters)
        {
            foreach (var constraint in parameter.Constraints)
                Collect(constraint.ConstraintType, found);
        }
    }

    private static void CollectAttributes(IEnumerable<CustomAttribute> attributes, HashSet<string> found)
    {
        foreach (var attribute in attributes)
        {
            Collect(attribute.AttributeType, found);
            if (!attribute.HasConstructorArguments)
                continue;
            foreach (var argument in attribute.ConstructorArguments)
            {
                if (argument.Value is TypeReference typeReference)
                    Collect(typeReference, found);
            }
        }
    }

    private static void Collect(TypeReference? type, HashSet<string> found)
    {
        if (type is null)
            return;
        switch (type)
        {
            case GenericInstanceType generic:
                Collect(generic.ElementType, found);
                foreach (var argument in generic.GenericArguments)
                    Collect(argument, found);
                return;
            case ByReferenceType byRef:
                Collect(byRef.ElementType, found);
                return;
            case ArrayType array:
                Collect(array.ElementType, found);
                return;
            case PointerType pointer:
                Collect(pointer.ElementType, found);
                return;
            case RequiredModifierType required:
                Collect(required.ElementType, found);
                return;
            case OptionalModifierType optional:
                Collect(optional.ElementType, found);
                return;
        }

        if (!string.IsNullOrEmpty(type.FullName))
            found.Add(type.FullName);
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

    public static int TypeCountInNamespace(Assembly assembly, string namespaceName)
    {
        using var module = ModuleDefinition.ReadModule(
            assembly.Location,
            new ReaderParameters { ReadingMode = ReadingMode.Deferred });
        return module.GetTypes().Count(type => InNamespace(type.FullName, namespaceName));
    }

    /// <summary>
    /// Adapter lọc kết quả OnionLayerViolations theo namespace nguồn và prefix đích, không phải bộ luật riêng.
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
        return OnionLayerViolations(assembly, root)
            .Where(hit => InNamespace(hit.SourceType, applicationNamespace)
                && forbiddenPrefixes.Any(prefix => MatchesPrefix(hit.TargetType, prefix)))
            .Select(hit => hit.SourceType[(hit.SourceType.LastIndexOfAny(['.', '+']) + 1)..])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    private static bool InNamespace(string fullName, string namespaceName)
    {
        var name = fullName.Replace('/', '.');
        return name == namespaceName
            || name.StartsWith(namespaceName + ".", StringComparison.Ordinal)
            || name.StartsWith(namespaceName + "+", StringComparison.Ordinal);
    }

    private static bool MatchesPrefix(string fullName, string prefix)
    {
        var name = fullName.Replace('/', '.');
        return name == prefix
            || name.StartsWith(prefix + ".", StringComparison.Ordinal)
            || name.StartsWith(prefix + "+", StringComparison.Ordinal);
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
