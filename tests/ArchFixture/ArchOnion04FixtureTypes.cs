using Backend.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Crm
{
    public static class ArchOnion04RootConsumer
    {
        public static Type ContextType() => typeof(IAppDbContext);
    }
}

namespace Backend.Modules.Crm.ArchOnion04Fixtures.Application
{
    public static class AspNetParameter
    {
        public static void Accept(HttpContext context) => GC.KeepAlive(context);
    }

    public abstract class EfBase : DbContext;

    public sealed class GenericField
    {
        public List<DbSet<object>>? Sets;
    }

    public static class Outer
    {
        public static class Nested
        {
            public static Type ContextType() => typeof(IAppDbContext);
        }
    }

    public static class LambdaBody
    {
        public static Func<Task> Create(object token) => async () =>
        {
            await Task.Yield();
            GC.KeepAlive(token);
            GC.KeepAlive(typeof(IAppDbContext));
        };
    }

    public static class SimilarNames
    {
        public static Type[] Types() =>
        [
            typeof(global::ArchOnion04Fixture.Lookalikes.IAppDbContext),
            typeof(global::ArchOnion04Fixture.Lookalikes.AppDbContext),
            typeof(global::Microsoft.EntityFrameworkCoreX.DbSet<>),
        ];
    }
}

namespace Backend.Modules.CrmX
{
    public static class ArchOnion04OutsideModule
    {
        public static Type ContextType() => typeof(IAppDbContext);
    }
}

namespace Backend.Modules.PageMessage
{
    public static class ArchOnion04RootConsumer
    {
        public static async Task<Type> ContextTypeAsync()
        {
            await Task.Yield();
            return typeof(AppDbContext);
        }
    }
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures
{
    public sealed class UnlayeredType
    {
        public sealed class Nested;
    }
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures.Api
{
    public sealed class Endpoint;
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures.ApplicationLike
{
    public sealed class SimilarSegmentType;
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures.Application.Infrastructure
{
    public sealed class MisplacedType;
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures.Domain
{
    public sealed class Rule;
}

namespace Backend.Modules.PageMessage.ArchOnion04Fixtures.Infrastructure
{
    public sealed class Store;
}

namespace ArchOnion04Fixture.Lookalikes
{
    public interface IAppDbContext;
    public sealed class AppDbContext;
}

namespace Microsoft.EntityFrameworkCoreX
{
    public sealed class DbSet<T>;
}
