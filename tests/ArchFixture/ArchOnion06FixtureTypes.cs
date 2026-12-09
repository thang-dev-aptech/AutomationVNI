using Backend.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Backend.Modules.Post.ArchOnion06Fixtures.Application
{
    public static class ContextContract
    {
        public static Type[] References() => [typeof(IAppDbContext), typeof(AppDbContext)];
    }

    public static class EntityFrameworkCoreReference
    {
        public static Type References() => typeof(DbContext);
    }

    public static class AspNetCoreReference
    {
        public static Type References() => typeof(HttpContext);
    }
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Application.Infrastructure
{
    public sealed class MisplacedType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Application
{
    public sealed class CleanType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Infrastructure
{
    public sealed class CleanType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Infrastructure.Application
{
    public sealed class MisplacedType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Domain
{
    public sealed class CleanType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Domain.Infrastructure
{
    public sealed class MisplacedType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Api
{
    public sealed class CleanType;
}

namespace Backend.Modules.Post.ArchOnion06Fixtures.Api.Infrastructure
{
    public sealed class MisplacedType;
}

namespace Backend.Modules.Postcard
{
    public sealed class ArchOnion06OutsideModule;
}
