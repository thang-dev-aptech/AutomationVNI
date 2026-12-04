namespace OnionFixture.Modules
{
    public static class OnionFixtureMarker;
}

namespace OnionFixture.Modules.Alpha.Domain.Nested
{
    public static class Forbidden
    {
        public static void Signature(Microsoft.EntityFrameworkCore.DbContext db, Microsoft.AspNetCore.Mvc.ControllerBase controller, System.Net.Http.HttpClient client, Backend.Data.AppDbContext context, OnionFixture.Modules.Alpha.Application.Service service, OnionFixture.Modules.Beta.Infrastructure.Storage storage) { }
    }

    public static class Allowed
    {
        public static void Signature(OnionFixture.Modules.Beta.Domain.Entity entity, OnionFixture.Modules.Alpha.Applicationish.Service service) { }
    }
}

namespace OnionFixture.Modules.Alpha.Application
{
    public sealed class Service;
    public static class Forbidden
    {
        public static void Signature(OnionFixture.Modules.Alpha.Infrastructure.Storage local, OnionFixture.Modules.Beta.Infrastructure.Storage remote) { }
        public static object Body() => new OnionFixture.Modules.Beta.Infrastructure.Storage();
    }
    public static class Other
    {
        public static void Signature(OnionFixture.Modules.Alpha.Infrastructure.Storage local) { }
    }
}

namespace OnionFixture.Modules.Alpha.Infrastructure { public sealed class Storage; }
namespace OnionFixture.Modules.Beta.Infrastructure { public sealed class Storage; }
namespace OnionFixture.Modules.Beta.Domain { public sealed class Entity; }
namespace OnionFixture.Modules.Alpha.Applicationish { public sealed class Service; }
namespace OnionFixture.Modules.PageMessage.Application.Nested
{
    public static class Forbidden
    {
        public static void Signature(OnionFixture.Modules.Crm.Customer customer, OnionFixture.Modules.Crmish.Customer other) { }
    }
}
namespace OnionFixture.Modules.Crm { public sealed class Customer; }
namespace OnionFixture.Modules.Crmish { public sealed class Customer; }
namespace OnionFixture.Modules.Alpha.Domainish
{
    public static class Allowed
    {
        public static void Signature(System.Net.Http.HttpClient client) { }
    }
}

namespace OnionFixture.Modules.Gamma
{
    public sealed class Application
    {
        public void Use(System.Net.Http.HttpClient client) { }
    }
}

namespace OnionFixture.Modules.Alpha.Infrastructure.Application
{
    public static class InfrastructureFirst
    {
        public static void Use(System.Net.Http.HttpClient client) { }
    }
}

namespace OnionFixture.Modules.Application.Domain
{
    public static class ModuleNamedApplication
    {
        public static void Use(Backend.Data.AppDbContext context) { }
    }
}

namespace OnionFixture.Modules.Alpha.Domain
{
    public static class PlainTypeTarget
    {
        public static void Use(OnionFixture.Modules.Gamma.Application target) { }
    }
}

namespace OnionFixture.Modules.Alpha.Application
{
    public static class BodyOnly
    {
        public static object Create() => new OnionFixture.Modules.Beta.Infrastructure.Storage();
    }
}

namespace OnionCrmFixture.Modules
{
    public class Crm
    {
        public class Contact;
    }
}

namespace OnionCrmFixture.Modules.PageMessage.Application
{
    public static class UsesCrmNamedClass
    {
        public static void Accept(OnionCrmFixture.Modules.Crm value, OnionCrmFixture.Modules.Crm.Contact nested) { }
    }
}

namespace OnionGenericFixture.Modules.Crm.Sub
{
    public class Outer<T>
    {
        public class Inner<U>;
    }
}

namespace OnionGenericFixture.Modules.Crmish
{
    public sealed class Customer;
}

namespace OnionGenericFixture.Modules.PageMessage.Application
{
    public static class UsesCrmViaGenericCall
    {
        private static T? Take<T>() => default;
        public static void Run() => Take<OnionGenericFixture.Modules.Crm.Sub.Outer<int>.Inner<string>>();
    }

    public static class UsesCrmNestedGenericSignature
    {
        public static void Accept(OnionGenericFixture.Modules.Crm.Sub.Outer<int>.Inner<string> value) { }
    }

    public static class UsesCrmishViaGenericCall
    {
        private static T? Take<T>() => default;
        public static void Run() => Take<OnionGenericFixture.Modules.Crmish.Customer>();
    }
}

namespace OnionGenericFixture.Modules.Alpha.Domain
{
    public static class MethodConstraint
    {
        public static void Use<T>() where T : System.Net.Http.HttpClient { }
    }

    public sealed class TypeConstraint<T> where T : System.Net.Http.HttpClient;
}

namespace OnionAttrFixture.Modules.Crm
{
    public sealed class Customer;
    public sealed class CUSTOMER;
    public enum Kind { A }
}

namespace OnionAttrFixture.Modules.Shared
{
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    public sealed class MarkerAttribute : Attribute
    {
        public MarkerAttribute() { }
        public MarkerAttribute(object value) { }
        public MarkerAttribute(Type[] types) { }
        public Type? Named;
        public object? NamedValue { get; set; }
    }
}

namespace OnionAttrFixture.Modules.PageMessage.Application
{
    using OnionAttrFixture.Modules.Shared;

    [Marker(Named = typeof(OnionAttrFixture.Modules.Crm.Customer))]
    public static class NamedFieldArgument { }

    [Marker(NamedValue = typeof(OnionAttrFixture.Modules.Crm.Customer))]
    public static class NamedPropertyArgument { }

    [Marker(new[] { typeof(OnionAttrFixture.Modules.Crm.Customer) })]
    public static class ArrayArgument { }

    [Marker((object)typeof(OnionAttrFixture.Modules.Crm.Customer))]
    public static class BoxedArgument { }

    [Marker(OnionAttrFixture.Modules.Crm.Kind.A)]
    public static class EnumArgument { }

    public static class FieldSite
    {
        [Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))]
        public static int Value;
    }

    public static class PropertySite
    {
        [Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))]
        public static int Value { get; set; }
    }

    public static class EventSite
    {
        [Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))]
        public static event Action? Changed;
        public static void Raise() => Changed?.Invoke();
    }

    public static class ParameterSite
    {
        public static void Use([Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))] int value) { }
    }

    public static class ReturnSite
    {
        [return: Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))]
        public static int Use() => 0;
    }

    public sealed class TypeGenericParameterSite<[Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))] T>;

    public static class MethodGenericParameterSite
    {
        public static void Use<[Marker(typeof(OnionAttrFixture.Modules.Crm.Customer))] T>() { }
    }

    public static class UsesBothCases
    {
        public static void Use(OnionAttrFixture.Modules.Crm.Customer lower, OnionAttrFixture.Modules.Crm.CUSTOMER upper) { }
    }
}

namespace OnionKindsFixture.Modules.Crm
{
    public class Customer;
    public interface ICustomer;
    public sealed class CustomerException : Exception;
    public static class Holder
    {
        public sealed class Target;
    }
}

namespace OnionKindsFixture.Modules.PageMessage.Application
{
    using OnionAttrFixture.Modules.Shared;

    public class BaseTypeSite : OnionKindsFixture.Modules.Crm.Customer;

    public sealed class InterfaceSite : OnionKindsFixture.Modules.Crm.ICustomer;

    public static class LocalVariableSite
    {
        public static bool Use(object value)
        {
            var customer = value as OnionKindsFixture.Modules.Crm.Customer;
            return customer is not null;
        }
    }

    public static class CatchSite
    {
        public static void Use(Action action)
        {
            try
            {
                action();
            }
            catch (OnionKindsFixture.Modules.Crm.CustomerException)
            {
            }
        }
    }

    public static class ArraySite
    {
        public static void Use(OnionKindsFixture.Modules.Crm.Customer[] items) { }
    }

    public static class ByRefSite
    {
        public static void Use(ref OnionKindsFixture.Modules.Crm.Customer item) { }
    }

    public static class MethodAttributeSite
    {
        [Marker(typeof(OnionKindsFixture.Modules.Crm.Customer))]
        public static void Use() { }
    }

    public static class NestedTargetSite
    {
        public static void Use(OnionKindsFixture.Modules.Crm.Holder.Target target) { }
    }
}
