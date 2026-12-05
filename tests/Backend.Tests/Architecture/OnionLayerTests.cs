using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Reflection;
using Fixture.Modules;
using Xunit;

namespace Backend.Tests.Architecture;

public sealed class OnionLayerTests
{
    private static (string Source, string Target)[] Detect(Assembly assembly, string root)
        => ArchRules.OnionLayerViolations(assembly, root).Select(hit => (hit.SourceType, hit.TargetType)).ToArray();

    [Fact]
    public void Backend_LayersHaveTypesAndNoViolations()
    {
        var assemblies = ProductionAssemblies.All;
        Assert.True(assemblies.Sum(assembly =>
            ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.Crm.Opportunities.Domain")) > 0);
        Assert.True(assemblies.Sum(assembly =>
            ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.Crm.Opportunities.Application")) > 0);
        Assert.True(assemblies.Sum(assembly =>
            ArchRules.TypeCountInNamespace(assembly, "Backend.Modules.PageMessage.Application")) > 0);
        Assert.Empty(assemblies.SelectMany(assembly => Detect(assembly, "Backend.Modules")));
    }

    private static readonly ArchRules.LayerViolation[] NewFixtureExpected =
    [
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Microsoft.EntityFrameworkCore.DbContext"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Microsoft.AspNetCore.Mvc.ControllerBase"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "System.Net.Http.HttpClient"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "Backend.Data.AppDbContext"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "OnionFixture.Modules.Alpha.Application.Service"),
        new("OnionFixture.Modules.Alpha.Domain.Nested.Forbidden", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
        new("OnionFixture.Modules.Alpha.Application.Other", "OnionFixture.Modules.Alpha.Infrastructure.Storage"),
        new("OnionFixture.Modules.PageMessage.Application.Nested.Forbidden", "OnionFixture.Modules.Crm.Customer"),
        new("OnionFixture.Modules.Application.Domain.ModuleNamedApplication", "Backend.Data.AppDbContext"),
        new("OnionFixture.Modules.Alpha.Application.BodyOnly", "OnionFixture.Modules.Beta.Infrastructure.Storage"),
    ];

    [Fact]
    public void NewFixture_ReportsExactlyForbiddenPairs()
    {
        var actual = ArchRules.OnionLayerViolations(typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly, "OnionFixture.Modules");
        Assert.True(NewFixtureExpected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", NewFixtureExpected)}; actual: {string.Join(", ", actual)}");
    }

    [Fact]
    public void PageMessageCrmRule_MatchesNamespaceNotTypeName()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "OnionCrmFixture.Modules.PageMessage.Application") > 0);
        Assert.Empty(ArchRules.OnionLayerViolations(assembly, "OnionCrmFixture.Modules"));
    }

    [Fact]
    public void GenericArgumentsAndConstraints_AreCollected()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        ArchRules.LayerViolation[] expected =
        [
            new("OnionGenericFixture.Modules.Alpha.Domain.MethodConstraint", "System.Net.Http.HttpClient"),
            new("OnionGenericFixture.Modules.Alpha.Domain.TypeConstraint`1", "System.Net.Http.HttpClient"),
            new("OnionGenericFixture.Modules.PageMessage.Application.UsesCrmNestedGenericSignature", "OnionGenericFixture.Modules.Crm.Sub.Outer`1+Inner`1"),
            new("OnionGenericFixture.Modules.PageMessage.Application.UsesCrmViaGenericCall", "OnionGenericFixture.Modules.Crm.Sub.Outer`1+Inner`1"),
        ];
        var actual = ArchRules.OnionLayerViolations(assembly, "OnionGenericFixture.Modules");
        Assert.True(expected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", expected)}; actual: {string.Join(", ", actual)}");
    }

    private const string AttrRoot = "OnionAttrFixture.Modules";
    private const string AttrSource = "OnionAttrFixture.Modules.PageMessage.Application.";
    private const string AttrCustomer = "OnionAttrFixture.Modules.Crm.Customer";

    private static readonly ArchRules.LayerViolation[] AttrFixtureExpected =
    [
        new(AttrSource + "ArrayArgument", AttrCustomer),
        new(AttrSource + "BoxedArgument", AttrCustomer),
        new(AttrSource + "EnumArgument", "OnionAttrFixture.Modules.Crm.Kind"),
        new(AttrSource + "EventSite", AttrCustomer),
        new(AttrSource + "FieldSite", AttrCustomer),
        new(AttrSource + "MethodGenericParameterSite", AttrCustomer),
        new(AttrSource + "NamedFieldArgument", AttrCustomer),
        new(AttrSource + "NamedPropertyArgument", AttrCustomer),
        new(AttrSource + "ParameterSite", AttrCustomer),
        new(AttrSource + "PropertySite", AttrCustomer),
        new(AttrSource + "ReturnSite", AttrCustomer),
        new(AttrSource + "TypeGenericParameterSite`1", AttrCustomer),
        new(AttrSource + "UsesBothCases", AttrCustomer),
        new(AttrSource + "UsesBothCases", "OnionAttrFixture.Modules.Crm.CUSTOMER"),
    ];

    [Fact]
    public void AttributesAtEveryMetadataSiteAndArgumentForm_AreCollected()
    {
        var actual = ArchRules.OnionLayerViolations(typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly, AttrRoot);
        Assert.True(AttrFixtureExpected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", AttrFixtureExpected)}; actual: {string.Join(", ", actual)}");
    }

    private sealed class IgnoreCaseComparer : IEqualityComparer<ArchRules.LayerViolation>
    {
        public bool Equals(ArchRules.LayerViolation x, ArchRules.LayerViolation y)
            => StringComparer.OrdinalIgnoreCase.Equals(x.SourceType, y.SourceType)
                && StringComparer.OrdinalIgnoreCase.Equals(x.TargetType, y.TargetType);

        public int GetHashCode(ArchRules.LayerViolation value)
            => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.SourceType),
                StringComparer.OrdinalIgnoreCase.GetHashCode(value.TargetType));
    }

    [Fact]
    public void Waiver_MatchesExactPairOrdinalRegardlessOfDictionaryComparer()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        var waived = new ArchRules.LayerViolation(AttrSource + "UsesBothCases", AttrCustomer);
        var allowlist = new Dictionary<ArchRules.LayerViolation, string>(new IgnoreCaseComparer()) { [waived] = "fixture waiver" };
        var actual = ArchRules.OnionLayerViolations(assembly, AttrRoot, allowlist);
        Assert.True(AttrFixtureExpected.Where(hit => hit != waived).ToHashSet().SetEquals(actual),
            $"actual: {string.Join(", ", actual)}");
    }

    [Fact]
    public void NestedTypeNamedLikeFrameworkNamespace_IsClassifiedByMetadataNamespace()
    {
        using var module = ModuleDefinition.CreateModule("probe", ModuleKind.Dll);
        var http = new TypeReference("System.Net", "Http", module, null);
        var local = new TypeReference("", "LocalType", module, null) { DeclaringType = http };
        var client = new TypeReference("System.Net.Http", "HttpClient", module, null);
        var nestedClient = new TypeReference("", "Inner", module, null) { DeclaringType = client };

        Assert.Equal("System.Net", ArchRules.NamespaceOf(local));
        Assert.False(ArchRules.IsForbiddenFramework(ArchRules.NamespaceOf(local)));
        Assert.True(ArchRules.IsForbiddenFramework(ArchRules.NamespaceOf(client)));
        Assert.True(ArchRules.IsForbiddenFramework(ArchRules.NamespaceOf(nestedClient)));
        Assert.False(ArchRules.IsForbiddenFramework("System.Net.HttpX"));
    }

    [Fact]
    public void TypeCountInNamespace_IgnoresClassNamedLikeLayer()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        Assert.Equal(0, ArchRules.TypeCountInNamespace(assembly, "OnionFixture.Modules.Gamma.Application"));
        Assert.True(ArchRules.TypeCountInNamespace(assembly, "OnionFixture.Modules.Gamma") > 0);
    }

    private const string KindsSource = "OnionKindsFixture.Modules.PageMessage.Application.";
    private const string KindsCustomer = "OnionKindsFixture.Modules.Crm.Customer";

    [Fact]
    public void EachReferenceKind_IsCollected()
    {
        ArchRules.LayerViolation[] expected =
        [
            new(KindsSource + "ArraySite", KindsCustomer),
            new(KindsSource + "BaseTypeSite", KindsCustomer),
            new(KindsSource + "ByRefSite", KindsCustomer),
            new(KindsSource + "CatchSite", "OnionKindsFixture.Modules.Crm.CustomerException"),
            new(KindsSource + "InterfaceSite", "OnionKindsFixture.Modules.Crm.ICustomer"),
            new(KindsSource + "LocalVariableSite", KindsCustomer),
            new(KindsSource + "MethodAttributeSite", KindsCustomer),
            new(KindsSource + "NestedTargetSite", "OnionKindsFixture.Modules.Crm.Holder+Target"),
        ];
        var actual = ArchRules.OnionLayerViolations(
            typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly, "OnionKindsFixture.Modules");
        Assert.True(expected.ToHashSet().SetEquals(actual),
            $"Expected: {string.Join(", ", expected)}; actual: {string.Join(", ", actual)}");
    }

    /// <summary>
    /// Mỗi loại khai báo được kiểm riêng trên type dựng bằng Cecil, vì C# luôn sinh thêm operand IL
    /// (vd. lời gọi constructor lớp cha, isinst) làm che việc bỏ sót loại khai báo đó.
    /// </summary>
    [Theory]
    [InlineData("BaseType")]
    [InlineData("Field")]
    [InlineData("Property")]
    [InlineData("Event")]
    [InlineData("LocalVariable")]
    public void DeclarationKind_IsCollectedInIsolation(string kind)
    {
        using var module = ModuleDefinition.CreateModule("probe", ModuleKind.Dll);
        var target = new TypeReference("Root.Modules.Crm", "Customer", module, null);
        var source = new TypeDefinition("Root.Modules.PageMessage.Application", "Isolated",
            Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
        switch (kind)
        {
            case "BaseType":
                source.BaseType = target;
                break;
            case "Field":
                source.Fields.Add(new FieldDefinition("Value", Mono.Cecil.FieldAttributes.Public, target));
                break;
            case "Property":
                source.Properties.Add(new PropertyDefinition("Value", Mono.Cecil.PropertyAttributes.None, target));
                break;
            case "Event":
                source.Events.Add(new EventDefinition("Changed", Mono.Cecil.EventAttributes.None, target));
                break;
            case "LocalVariable":
                var method = new MethodDefinition("Use", Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
                method.Body.Variables.Add(new Mono.Cecil.Cil.VariableDefinition(target));
                method.Body.GetILProcessor().Emit(Mono.Cecil.Cil.OpCodes.Ret);
                source.Methods.Add(method);
                break;
        }

        module.Types.Add(source);
        var names = ArchRules.TypeReferences(source).Keys.ToHashSet();
        Assert.Contains("Root.Modules.Crm.Customer", names);

        var control = new TypeDefinition("Root.Modules.PageMessage.Application", "Control",
            Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
        module.Types.Add(control);
        Assert.DoesNotContain("Root.Modules.Crm.Customer", ArchRules.TypeReferences(control).Keys);
    }

    [Theory]
    [InlineData("Castclass")]
    [InlineData("Ldtoken")]
    [InlineData("CalledMethodReturn")]
    [InlineData("CalledMethodParameter")]
    [InlineData("AccessedFieldType")]
    [InlineData("AccessedFieldDeclaringType")]
    [InlineData("OwnMethodReturnType")]
    [InlineData("AttributeType")]
    [InlineData("NestedGenericArgument")]
    public void OperandAndNestedGenericKinds_AreCollectedInIsolation(string kind)
    {
        using var module = ModuleDefinition.CreateModule("probe", ModuleKind.Dll);
        var source = CreateSource("Isolated", "Root.Modules.Crm");
        var control = CreateSource("Control", "Root.Modules.Crmish");

        Assert.Contains("Root.Modules.Crm.Customer", ArchRules.TypeReferences(source).Keys);
        var controlNames = ArchRules.TypeReferences(control).Keys;
        Assert.DoesNotContain("Root.Modules.Crm.Customer", controlNames);
        Assert.Contains("Root.Modules.Crmish.Customer", controlNames);

        TypeDefinition CreateSource(string name, string targetNamespace)
        {
            var target = new TypeReference(targetNamespace, "Customer", module, null);
            var sourceType = new TypeDefinition("Root.Modules.PageMessage.Application", name,
                Mono.Cecil.TypeAttributes.Public | Mono.Cecil.TypeAttributes.Class, module.TypeSystem.Object);
            module.Types.Add(sourceType);

            if (kind == "AttributeType")
            {
                var constructor = new MethodReference(".ctor", module.TypeSystem.Void, target) { HasThis = true };
                sourceType.CustomAttributes.Add(new CustomAttribute(constructor));
                return sourceType;
            }

            if (kind == "NestedGenericArgument")
            {
                var box = new TypeReference("Root.Modules.Shared", "Box`1", module, null);
                var inner = new GenericInstanceType(box);
                inner.GenericArguments.Add(target);
                var outer = new GenericInstanceType(box);
                outer.GenericArguments.Add(inner);
                sourceType.Fields.Add(new FieldDefinition("Value", Mono.Cecil.FieldAttributes.Public, outer));
                return sourceType;
            }

            var helper = new TypeReference("Root.Modules.Shared", "Helper", module, null);
            var method = new MethodDefinition("Use",
                Mono.Cecil.MethodAttributes.Public | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
            sourceType.Methods.Add(method);
            var il = method.Body.GetILProcessor();
            switch (kind)
            {
                case "Castclass":
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Castclass, target);
                    il.Emit(OpCodes.Pop);
                    break;
                case "Ldtoken":
                    il.Emit(OpCodes.Ldtoken, target);
                    il.Emit(OpCodes.Pop);
                    break;
                case "CalledMethodReturn":
                    il.Emit(OpCodes.Call, new MethodReference("Get", target, helper));
                    il.Emit(OpCodes.Pop);
                    break;
                case "CalledMethodParameter":
                    var called = new MethodReference("Set", module.TypeSystem.Void, helper);
                    called.Parameters.Add(new ParameterDefinition(target));
                    il.Emit(OpCodes.Ldnull);
                    il.Emit(OpCodes.Call, called);
                    break;
                case "AccessedFieldType":
                    il.Emit(OpCodes.Ldsfld, new FieldReference("Value", target, helper));
                    il.Emit(OpCodes.Pop);
                    break;
                case "AccessedFieldDeclaringType":
                    il.Emit(OpCodes.Ldsfld, new FieldReference("Value", module.TypeSystem.Int32, target));
                    il.Emit(OpCodes.Pop);
                    break;
                case "OwnMethodReturnType":
                    method.ReturnType = target;
                    il.Emit(OpCodes.Ldnull);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }

            il.Emit(OpCodes.Ret);
            return sourceType;
        }
    }

    [Fact]
    public void NestedTypeName_DoesNotCollideWithNamespaceTypeName()
    {
        using var module = ModuleDefinition.CreateModule("probe", ModuleKind.Dll);
        var outer = new TypeReference("Root.Modules.Crm", "Collision", module, null);
        var nested = new TypeReference("", "Target", module, null) { DeclaringType = outer };
        var namespaced = new TypeReference("Root.Modules.Crm.Collision", "Target", module, null);

        Assert.Equal("Root.Modules.Crm.Collision+Target", ArchRules.DisplayName(nested));
        Assert.Equal("Root.Modules.Crm.Collision.Target", ArchRules.DisplayName(namespaced));
    }

    [Fact]
    public void NewFixture_WaiverAppliesOnlyToSpecifiedPairAndCall()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        var waived = new ArchRules.LayerViolation("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage");
        var allowlist = new Dictionary<ArchRules.LayerViolation, string> { [waived] = "fixture waiver" };
        var actual = ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules", allowlist);
        Assert.True(NewFixtureExpected.Where(hit => hit != waived).ToHashSet().SetEquals(actual));
        Assert.True(NewFixtureExpected.ToHashSet().SetEquals(ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules")));
    }

    [Fact]
    public void NewFixture_WaiverRequiresNonBlankReason()
    {
        var assembly = typeof(OnionFixture.Modules.OnionFixtureMarker).Assembly;
        var waived = new ArchRules.LayerViolation("OnionFixture.Modules.Alpha.Application.Forbidden", "OnionFixture.Modules.Alpha.Infrastructure.Storage");
        foreach (var reason in new[] { "", "  " })
        {
            var allowlist = new Dictionary<ArchRules.LayerViolation, string> { [waived] = reason };
            Assert.Throws<ArgumentException>(() => ArchRules.OnionLayerViolations(assembly, "OnionFixture.Modules", allowlist));
        }
    }

    [Fact]
    public void Fixture_ReportsForbiddenSourceAndTargetTypesInStableOrder()
    {
        var assembly = typeof(ArchFixtureMarker).Assembly;
        var hits = Detect(assembly, "Fixture.Modules");
        Assert.Contains(("Fixture.Modules.Crm.Opportunities.Domain.BadRule", "Backend.Data.AppDbContext"), hits);
        Assert.Contains(("Fixture.Modules.Crm.Opportunities.Application.BadUseCase", "System.Net.Http.HttpClient"), hits);
        Assert.Contains(("Fixture.Modules.PageMessage.Application.BadPort", "Backend.Data.AppDbContext"), hits);
        Assert.Equal(hits.OrderBy(hit => hit.Source, StringComparer.Ordinal).ThenBy(hit => hit.Target, StringComparer.Ordinal), hits);
        Assert.Equal(hits, Detect(assembly, "Fixture.Modules"));
    }
}
