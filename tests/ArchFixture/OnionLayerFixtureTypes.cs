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
